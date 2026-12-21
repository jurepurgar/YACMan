using System.ComponentModel;
using System.Runtime.InteropServices;

namespace YACMan.App;

internal static partial class PackageOrigin
{
    private const int ErrorInsufficientBuffer = 122;
    private const int AppModelErrorNoPackage = 15700;
    private const int Store = 3;

    public static unsafe bool IsMicrosoftStore()
    {
        uint length = 0;
        int result = GetCurrentPackageFullName(&length, null);
        if (result == AppModelErrorNoPackage)
        {
            return false;
        }
        if (result != ErrorInsufficientBuffer)
        {
            throw new Win32Exception(result);
        }

        char[] buffer = new char[length];
        fixed (char* nameBuffer = buffer)
        {
            result = GetCurrentPackageFullName(&length, nameBuffer);
        }
        if (result != 0)
        {
            throw new Win32Exception(result);
        }
        string name = new(buffer, 0, checked((int)length - 1));
        int origin;
        fixed (char* packageName = name)
        {
            result = GetStagedPackageOrigin(packageName, &origin);
        }
        if (result != 0)
        {
            throw new Win32Exception(result);
        }
        if (origin is < 1 or > 7)
        {
            throw new InvalidOperationException("Windows could not determine the package origin.");
        }
        return origin == Store;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetCurrentPackageFullName", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int GetCurrentPackageFullName(uint* packageFullNameLength, char* packageFullName);

    [LibraryImport("kernelbase.dll", EntryPoint = "GetStagedPackageOrigin", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int GetStagedPackageOrigin(char* packageFullName, int* origin);
}
