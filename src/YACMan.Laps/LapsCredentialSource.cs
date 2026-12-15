using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using YACMan.Abstractions.Credentials;

namespace YACMan.Laps;

// Retrieves Windows LAPS and legacy LAPS passwords with the Windows LAPS module's Get-LapsADPassword cmdlet, hosted in-process.
// The machine running YACMan must be domain joined. One runspace is created lazily and reused for the life of the source.
public sealed class LapsCredentialSource : IExternalCredentialSource, IDisposable
{
    public const string SourceId = "laps";

    private static readonly string ModulePath = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "Modules", "LAPS", "LAPS.psd1");

    private readonly SemaphoreSlim gate = new(1, 1);
    private Runspace? runspace;

    public string Id => SourceId;
    public string DisplayName => "LAPS";

    public async ValueTask<ExternalCredential> GetCredentialAsync<TLookup>(ExternalCredentialRequest<TLookup> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Lookup is not LapsLookup lookup)
        {
            throw new ExternalCredentialException($"LAPS does not support lookup data of type {typeof(TLookup).Name}.");
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Runspace rs = await GetRunspaceAsync().ConfigureAwait(false);
            using PowerShell ps = PowerShell.Create(rs);
            ps.AddCommand("Get-LapsADPassword").AddParameter("Identity", request.Target).AddParameter("ErrorAction", "Stop");
            if (lookup.Domain is not null)
            {
                ps.AddParameter("Domain", lookup.Domain);
            }

            SecureString? lookupPassword = null;
            try
            {
                if (lookup.Identity is { } identity)
                {
                    lookupPassword = ToSecureString(identity.Password.Span);
                    // The same identity is used to query AD and to decrypt encrypted passwords.
                    PSCredential credential = new(FormatAccount(identity), lookupPassword);
                    ps.AddParameter("Credential", credential).AddParameter("DecryptionCredential", credential);
                }

                using CancellationTokenRegistration registration = cancellationToken.Register(static state => ((PowerShell)state!).Stop(), ps);
                PSDataCollection<PSObject> results;
                try
                {
                    results = await ps.InvokeAsync().ConfigureAwait(false);
                }
                catch (PipelineStoppedException) when (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                catch (RuntimeException ex)
                {
                    throw new ExternalCredentialException($"LAPS lookup for '{request.Target}' failed: {ex.Message}", ex);
                }

                return ToCredential(request.Target, lookup, results, ps);
            }
            finally
            {
                lookupPassword?.Dispose();
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        runspace?.Dispose();
        runspace = null;
        gate.Dispose();
    }

    private async Task<Runspace> GetRunspaceAsync()
    {
        if (runspace is not null)
        {
            return runspace;
        }

        if (!File.Exists(ModulePath))
        {
            throw new ExternalCredentialException("The Windows LAPS PowerShell module is not installed on this machine.");
        }

        Runspace created = await Task.Run(() =>
        {
            InitialSessionState state = InitialSessionState.CreateDefault();
            // Only affects this private runspace so the module can load regardless of the machine's policy.
            state.ExecutionPolicy = Microsoft.PowerShell.ExecutionPolicy.Bypass;
            Runspace rs = RunspaceFactory.CreateRunspace(state);
            try
            {
                rs.Open();
                using PowerShell ps = PowerShell.Create(rs);
                ps.AddCommand("Import-Module").AddParameter("Name", ModulePath).AddParameter("ErrorAction", "Stop");
                ps.Invoke();
                return rs;
            }
            catch (Exception ex)
            {
                rs.Dispose();
                throw new ExternalCredentialException($"The Windows LAPS PowerShell module could not be loaded: {ex.Message}", ex);
            }
        }).ConfigureAwait(false);
        runspace = created;
        return created;
    }

    private ExternalCredential ToCredential(string target, LapsLookup lookup, PSDataCollection<PSObject> results, PowerShell ps)
    {
        PSObject item = results.FirstOrDefault()
            ?? throw new ExternalCredentialException(ps.Streams.Error.Count > 0
                ? $"LAPS lookup for '{target}' failed: {ps.Streams.Error[0].Exception.Message}"
                : $"No LAPS password was returned for '{target}'.");
        string status = GetString(item, "DecryptionStatus") ?? "NotApplicable";
        if (status is not ("Success" or "NotApplicable"))
        {
            string decryptor = GetString(item, "AuthorizedDecryptor") ?? "unknown";
            throw new ExternalCredentialException(
                $"The LAPS password for '{target}' could not be decrypted ({status}). Authorized decryptor: {decryptor}.");
        }

        object? value = item.Properties["Password"]?.Value;
        if ((value is PSObject wrapped ? wrapped.BaseObject : value) is not SecureString { Length: > 0 } secure)
        {
            throw new ExternalCredentialException($"No LAPS password is available for '{target}'.");
        }

        byte[] password = ToUtf8(secure);
        secure.Dispose();
        string computer = GetString(item, "ComputerName") ?? target.Split('.')[0];
        // Legacy LAPS does not report the managed account; it is the built-in administrator.
        string account = GetString(item, "Account") ?? "Administrator";
        DateTimeOffset? expires = GetDate(item, "ExpirationTimestamp");
        Dictionary<string, string> properties = new() { ["source"] = GetString(item, "Source") ?? "", ["decryptionStatus"] = status };
        AddIfPresent(properties, "distinguishedName", GetString(item, "DistinguishedName"));
        AddIfPresent(properties, "authorizedDecryptor", GetString(item, "AuthorizedDecryptor"));
        AddIfPresent(properties, "passwordUpdateTime", GetDate(item, "PasswordUpdateTime")?.ToString("o"));
        AddIfPresent(properties, "domain", lookup.Domain);
        ExternalCredentialMetadata metadata = new(Id, $"{computer}\\{account}", $"{computer} local administrator ({account})",
            "Local administrator password managed by LAPS.", expires, DateTimeOffset.UtcNow, properties);
        return new ExternalCredential(account, computer, password, metadata);
    }

    private static void AddIfPresent(Dictionary<string, string> properties, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            properties[key] = value;
        }
    }

    private static string? GetString(PSObject item, string name)
    {
        string? value = item.Properties[name]?.Value?.ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static DateTimeOffset? GetDate(PSObject item, string name) => item.Properties[name]?.Value switch
    {
        DateTime date => new DateTimeOffset(date),
        DateTimeOffset date => date,
        _ => null,
    };

    private static string FormatAccount(ExternalLookupIdentity identity) =>
        string.IsNullOrEmpty(identity.Domain) || identity.Username.Contains('\\') || identity.Username.Contains('@')
            ? identity.Username : $"{identity.Domain}\\{identity.Username}";

    private static SecureString ToSecureString(ReadOnlySpan<byte> utf8)
    {
        char[] chars = new char[Encoding.UTF8.GetMaxCharCount(utf8.Length)];
        try
        {
            int count = Encoding.UTF8.GetChars(utf8, chars);
            SecureString secure = new();
            for (int i = 0; i < count; i++)
            {
                secure.AppendChar(chars[i]);
            }

            secure.MakeReadOnly();
            return secure;
        }
        finally
        {
            Array.Clear(chars);
        }
    }

    private static byte[] ToUtf8(SecureString secure)
    {
        IntPtr pointer = Marshal.SecureStringToGlobalAllocUnicode(secure);
        char[] chars = new char[secure.Length];
        try
        {
            Marshal.Copy(pointer, chars, 0, chars.Length);
            return Encoding.UTF8.GetBytes(chars);
        }
        finally
        {
            Array.Clear(chars);
            Marshal.ZeroFreeGlobalAllocUnicode(pointer);
        }
    }
}
