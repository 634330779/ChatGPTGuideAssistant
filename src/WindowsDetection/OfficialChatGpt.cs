using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Windows.Management.Deployment;

namespace ChatGPTGuideAssistant.WindowsDetection;

public static class OfficialChatGpt
{
    public const string StoreUrl = "https://apps.microsoft.com/detail/9PLM9XGG6VKS?hl=zh-CN";
    private static readonly string[] PackageFamilies =
        { "OpenAI.Codex_2p2nqsd0c76g0", "OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0" };
    private const int ErrorInsufficientBuffer = 122;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    internal static bool? IsInstalled()
    {
        var unknown = false;
        foreach (var family in PackageFamilies)
        {
            var installed = IsInstalled(family);
            if (installed == true)
            {
                return true;
            }

            unknown |= installed is null;
        }

        return unknown ? null : false;
    }

    private static bool? IsInstalled(string family)
    {
        uint count = 0;
        uint length = 0;
        var result = GetPackagesByPackageFamily(family, ref count, IntPtr.Zero, ref length, IntPtr.Zero);
        return result is 0 or ErrorInsufficientBuffer ? count > 0 : null;
    }

    internal static bool OwnsProcess(int processId)
    {
        using var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle.IsInvalid)
        {
            return false;
        }

        var name = new StringBuilder(128);
        var length = (uint)name.Capacity;
        return GetPackageFamilyName(handle, ref length, name) == 0 &&
            PackageFamilies.Contains(name.ToString(), StringComparer.OrdinalIgnoreCase);
    }

    public static async Task<bool> LaunchAsync()
    {
        var manager = new PackageManager();
        foreach (var family in PackageFamilies)
        {
            foreach (var package in manager.FindPackagesForUser(string.Empty, family))
            {
                var entries = await package.GetAppListEntriesAsync();
                if (entries.Count > 0 && await entries[0].LaunchAsync())
                {
                    return true;
                }
            }
        }

        return false;
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(
        uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFamilyName(
        SafeProcessHandle process, ref uint length, StringBuilder name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(
        string packageFamilyName, ref uint count, IntPtr names, ref uint length, IntPtr buffer);
}
