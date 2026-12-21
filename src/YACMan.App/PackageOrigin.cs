using System.ComponentModel;
using System.Runtime.InteropServices;

namespace YACMan.App;

internal static class PackageOrigin
{
    private const int ErrorInsufficientBuffer = 122;
    private const int AppModelErrorNoPackage = 15700;
    private const int Store = 3;

    public static bool IsMicrosoftStore()
    {
        uint length = 0;
        int result = GetCurrentPackageFullName(ref length, null);
        if (result == AppModelErrorNoPackage)
        {
            return false;
        }
        if (result != ErrorInsufficientBuffer)
        {
            throw new Win32Exception(result);
        }

        char[] buffer = new char[length];
        result = GetCurrentPackageFullName(ref length, buffer);
        if (result != 0)
        {
            throw new Win32Exception(result);
        }
        string name = new(buffer, 0, checked((int)length - 1));
        result = GetStagedPackageOrigin(name, out int origin);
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, [Out] char[]? packageFullName);

    [DllImport("kernelbase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetStagedPackageOrigin(string packageFullName, out int origin);
}
