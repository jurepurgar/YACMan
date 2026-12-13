using System.Reflection;
using System.Runtime.InteropServices;
using AxMSTSCLib;

namespace YACMan.Rdp;

internal static class RdpClientFactory
{
    private const int ClassNotRegistered = unchecked((int)0x80040154);
    private const int ClassNotAvailable = unchecked((int)0x80040111);

    // Add a new class ID and generated wrapper name here when supporting a newer client.
    private static readonly ClientVersion[] Versions =
    [
        new(11, new Guid("1DF7C823-B2D4-4B54-975A-F2AC5D7CF8B8")),
        new(10, new Guid("A0C63C30-F08D-4AB4-907C-34905D770C7D")),
        new(9, new Guid("8B918B82-7985-4C24-89DF-C33AD2BBFBCD"))
    ];

    internal static (AxHost Host, int Version, string? Warning) Create()
    {
        Assembly wrappers = typeof(AxMsRdpClient9NotSafeForScripting).Assembly;
        Type? FindWrapper(int number) => wrappers.GetType($"AxMSTSCLib.AxMsRdpClient{number}NotSafeForScripting");
        (int version, string? warning) = Select(CanActivate, number => FindWrapper(number) is not null);
        Type wrapperType = FindWrapper(version)!;
        try
        {
            if (Activator.CreateInstance(wrapperType) is not AxHost host)
            {
                throw new InvalidOperationException($"The RDP {version} wrapper is not a valid ActiveX host.");
            }
            return (host, version, warning);
        }
        catch (TargetInvocationException ex)
        {
            throw new InvalidOperationException($"Could not create the RDP {version} wrapper.", ex.InnerException ?? ex);
        }
    }

    internal static (int Version, string? Warning) Select(Func<Guid, bool> canActivate, Func<int, bool> hasWrapper)
    {
        List<int> missingWrappers = [];
        foreach (ClientVersion version in Versions)
        {
            if (!canActivate(version.ClassId))
            {
                continue;
            }

            if (!hasWrapper(version.Number))
            {
                missingWrappers.Add(version.Number);
                continue;
            }

            string? warning = missingWrappers.Count == 0 ? null :
                $"RDP {string.Join(", ", missingWrappers)} available but missing from the generated wrappers; using {version.Number}.";
            return (version.Number, warning);
        }

        string detail = missingWrappers.Count == 0 ? "No supported RDP control could be activated." :
            $"Installed RDP controls ({string.Join(", ", missingWrappers)}) are missing from the generated wrappers.";
        throw new InvalidOperationException($"{detail} RDP client 9 or newer is required.");
    }

    private static bool CanActivate(Guid classId)
    {
        object? instance = null;
        try
        {
            Type type = Type.GetTypeFromCLSID(classId, throwOnError: true)!;
            instance = Activator.CreateInstance(type)
                ?? throw new InvalidOperationException($"COM activation returned no RDP control for {classId}.");
            return true;
        }
        catch (COMException ex) when (ex.HResult is ClassNotRegistered or ClassNotAvailable)
        {
            return false;
        }
        finally
        {
            if (instance is not null)
            {
                Marshal.FinalReleaseComObject(instance);
            }
        }
    }

    private sealed record ClientVersion(int Number, Guid ClassId);
}
