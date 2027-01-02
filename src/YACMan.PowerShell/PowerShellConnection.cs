using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Security;
using System.Text;
using YACMan.Core.ConnectionSettings.PowerShell;
using YACMan.Core.ConnectionTree;
using AutomationPowerShell = System.Management.Automation.PowerShell;

namespace YACMan.PowerShell;

public sealed class PowerShellConnection : IAsyncDisposable
{
    private readonly Runspace runspace;
    private readonly YacManPowerShellHost? host;
    private readonly SecureString? password;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Lock disposeLock = new();
    private Task? disposeTask;
    private bool disposing;

    internal PowerShellConnection(Runspace runspace, SecureString? password = null, YacManPowerShellHost? host = null)
    {
        this.runspace = runspace;
        this.password = password;
        this.host = host;
    }

    public static async Task<PowerShellConnection> ConnectAsync(PowerShellRemotingPlan plan, ResolvedCredentials credentials)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(credentials);
        SecureString? password = null;
        Runspace? runspace = null;
        try
        {
            PSCredential? credential = null;
            if (credentials.Username is not null)
            {
                if (string.IsNullOrWhiteSpace(credentials.Username) || credentials.Password is null)
                {
                    throw new ArgumentException("A username and password are required for an explicit remoting credential.", nameof(credentials));
                }
                password = ToSecureString(credentials.Password.Bytes.Span);
                string username = FormatAccount(credentials.Username, credentials.Domain);
                credential = new(username, password);
            }
            else if (credentials.Password is not null || !string.IsNullOrWhiteSpace(credentials.Domain))
            {
                throw new ArgumentException("A username is required for an explicit remoting credential.", nameof(credentials));
            }

            WSManConnectionInfo info = CreateConnectionInfo(plan, credential);
            YacManPowerShellHost host = new();
            runspace = RunspaceFactory.CreateRunspace(host, info);
            await Task.Run(runspace.Open).ConfigureAwait(false);
            PowerShellConnection connection = new(runspace, password, host);
            runspace = null;
            password = null;
            return connection;
        }
        finally
        {
            try
            {
                runspace?.Dispose();
            }
            finally
            {
                password?.Dispose();
            }
        }
    }

    internal bool IsUsable => runspace.RunspaceStateInfo.State == RunspaceState.Opened;
    internal void SetHostOutput(Action<string>? write) => host?.SetOutput(write);
    internal void SetHostSize(int columns, int rows) => host?.Resize(columns, rows);

    public async Task<PowerShellCommandResult> InvokeInteractiveAsync(string script, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(script);
        PSCommand command = new();
        command.AddScript(script).AddCommand("Out-Default");
        return await InvokeAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PowerShellCommandResult> InvokeAsync(PSCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (disposeLock)
            {
                ObjectDisposedException.ThrowIf(disposing, this);
            }
            using AutomationPowerShell shell = AutomationPowerShell.Create(runspace);
            shell.Commands = command.Clone();
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Task<PSDataCollection<PSObject>> invocation = shell.InvokeAsync();
                using CancellationTokenRegistration registration = cancellationToken.Register(static state => ((AutomationPowerShell)state!).Stop(), shell);
                PSDataCollection<PSObject> output = await invocation.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return new([.. output], [.. shell.Streams.Error], [.. shell.Streams.Warning], [.. shell.Streams.Verbose],
                    [.. shell.Streams.Debug], [.. shell.Streams.Information]);
            }
            catch (PipelineStoppedException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (disposeLock)
        {
            disposing = true;
            return new(disposeTask ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            try
            {
                runspace.Dispose();
            }
            finally
            {
                password?.Dispose();
            }
        }
        finally
        {
            gate.Release();
        }
    }

    internal static WSManConnectionInfo CreateConnectionInfo(PowerShellRemotingPlan plan, PSCredential? credential)
    {
        PowerShellRemotingSettings settings = plan.Settings;
        return new(settings.UseHttps, plan.Host, settings.Port, "/wsman",
            $"http://schemas.microsoft.com/powershell/{settings.ConfigurationName}", credential)
        {
            OpenTimeout = 30000
        };
    }

    private static string FormatAccount(string username, string? domain) =>
        string.IsNullOrWhiteSpace(domain) || username.Contains('\\') || username.Contains('@')
            ? username : $"{domain}\\{username}";

    private static SecureString ToSecureString(ReadOnlySpan<byte> utf8)
    {
        char[] chars = new char[Encoding.UTF8.GetMaxCharCount(utf8.Length)];
        try
        {
            int count = Encoding.UTF8.GetChars(utf8, chars);
            SecureString value = new();
            for (int i = 0; i < count; i++)
            {
                value.AppendChar(chars[i]);
            }
            value.MakeReadOnly();
            return value;
        }
        finally
        {
            Array.Clear(chars);
        }
    }
}

public sealed record PowerShellCommandResult(
    IReadOnlyList<PSObject> Output,
    IReadOnlyList<ErrorRecord> Errors,
    IReadOnlyList<WarningRecord> Warnings,
    IReadOnlyList<VerboseRecord> Verbose,
    IReadOnlyList<DebugRecord> Debug,
    IReadOnlyList<InformationRecord> Information);
