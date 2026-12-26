using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security;
using System.Web;
using Microsoft.Win32;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ChatGPTGuideAssistant.WindowsDetection;

public static class ClashPartyDetection
{
    private const string ExecutableName = "Clash Party.exe";
    private const string InstallFolder = "Clash Party";

    public static (bool Installed, bool Imported, bool ProxyEnabled) Capture(Uri? subscription, bool allowOtherProfiles = false)
    {
        var installed = false;
        var imported = false;
        try
        {
            var installPath = FindInstallation();
            installed = installPath is not null;
            if (installPath is null)
            {
                return default;
            }

            if (subscription is null || allowOtherProfiles)
            {
                return (installed, false, allowOtherProfiles && HasSystemProxy(installPath));
            }

            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mihomo-party");
            var profiles = ReadYaml(Path.Combine(data, "profile.yaml"));
            if (profiles?.Children.TryGetValue(new YamlScalarNode("items"), out var items) != true ||
                items is not YamlSequenceNode entries)
            {
                return (installed, false, false);
            }

            var active = ReadScalar(profiles, "current");
            var activeImported = false;
            foreach (var entry in entries.Children.OfType<YamlMappingNode>())
            {
                var id = ReadScalar(entry, "id");
                if (string.IsNullOrEmpty(id) || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) ||
                    ReadScalar(entry, "type") != "remote" ||
                    !Uri.TryCreate(ReadScalar(entry, "url"), UriKind.Absolute, out var url) ||
                    !IsSameSubscription(url, subscription) ||
                    !File.Exists(Path.Combine(data, "profiles", id + ".yaml")))
                {
                    continue;
                }

                imported = true;
                activeImported |= id == active;
            }

            var proxyEnabled = activeImported && HasSystemProxy(installPath);
            return (installed, imported, proxyEnabled);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException or
            YamlException or ArgumentException or InvalidOperationException or Win32Exception)
        {
            return (installed, imported, false);
        }
    }

    public static bool IsSameSubscription(Uri first, Uri second)
    {
        if (first.Scheme is not ("http" or "https") || second.Scheme != first.Scheme ||
            first.UserInfo.Length != 0 || second.UserInfo.Length != 0 ||
            first.IdnHost != second.IdnHost || first.Port != second.Port || first.AbsolutePath != second.AbsolutePath)
        {
            return false;
        }

        return SubscriptionQuery(first).SequenceEqual(SubscriptionQuery(second));
    }

    private static IEnumerable<(string Key, string Value)> SubscriptionQuery(Uri uri)
    {
        // The platform appends a client template flag to the same subscription when using one-click import.
        var query = HttpUtility.ParseQueryString(uri.Query);
        return query.AllKeys.Where(key => key is not null && key != "flag")
            .OrderBy(key => key, StringComparer.Ordinal)
            .SelectMany(key => (query.GetValues(key) ?? []).Select(value => (key!, value)));
    }

    private static string? FindInstallation()
    {
        using var handler = Registry.ClassesRoot.OpenSubKey(@"clash\shell\open\command");
        var command = (handler?.GetValue(null) as string)?.Trim();
        var registeredExe = command?.StartsWith('"') == true ? command.Split('"')[1] : null;
        if (registeredExe is not null && Path.GetFileName(registeredExe).Equals(ExecutableName, StringComparison.OrdinalIgnoreCase) &&
            Path.IsPathFullyQualified(registeredExe) && File.Exists(registeredExe))
        {
            return Path.GetDirectoryName(registeredExe);
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[] { Path.Combine(programFiles, InstallFolder), Path.Combine(localAppData, "Programs", InstallFolder) }
            .FirstOrDefault(path => File.Exists(Path.Combine(path, ExecutableName)));
    }

    private static YamlMappingNode? ReadYaml(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > 1024 * 1024)
        {
            return null;
        }

        using var reader = new StreamReader(file);
        var yaml = new YamlStream();
        yaml.Load(reader);
        return yaml.Documents.FirstOrDefault()?.RootNode as YamlMappingNode;
    }

    private static string? ReadScalar(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out var value) && value is YamlScalarNode scalar ? scalar.Value : null;

    private static bool HasSystemProxy(string installPath)
    {
        using var settings = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
        if (settings?.GetValue("ProxyEnable") is not 1 ||
            settings.GetValue("ProxyServer") is not string server)
        {
            return false;
        }

        // WinINet can store one endpoint for all traffic or separate protocol-specific endpoints.
        var endpoint = server.Contains('=') ? server.Split(';', StringSplitOptions.TrimEntries)
            .FirstOrDefault(part => part.StartsWith("https=", StringComparison.OrdinalIgnoreCase))?[6..] : server.Trim();
        if (!Uri.TryCreate("http://" + endpoint, UriKind.Absolute, out var uri) || !uri.IsLoopback ||
            uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
        {
            return false;
        }

        var expectedCore = Path.Combine(installPath, "resources", "sidecar", "mihomo.exe");
        return GetListenerOwners(uri).Any(id =>
        {
            try
            {
                using var process = Process.GetProcessById(id);
                return string.Equals(process.MainModule?.FileName, expectedCore, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
            {
                return false;
            }
        });
    }

    private static IEnumerable<int> GetListenerOwners(Uri endpoint)
    {
        var localHost = endpoint.IdnHost.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        IPAddress.TryParse(endpoint.IdnHost, out var address);
        if (localHost || address?.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            foreach (var owner in ReadTcpListenerTable(endpoint.Port, localHost ? IPAddress.Loopback : address!, false))
            {
                yield return owner;
            }
        }

        if (localHost || address?.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            foreach (var owner in ReadTcpListenerTable(endpoint.Port, IPAddress.IPv6Loopback, true))
            {
                yield return owner;
            }
        }
    }

    private static List<int> ReadTcpListenerTable(int port, IPAddress address, bool ipv6)
    {
        const int ownerPidListener = 3;
        var family = ipv6 ? 23 : 2; // AF_INET6 / AF_INET
        var size = 0;
        var owners = new List<int>();
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, ownerPidListener, 0);
        if (size <= sizeof(uint))
        {
            return owners;
        }

        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, family, ownerPidListener, 0) != 0)
            {
                return owners;
            }

            // MIB_TCPROW_OWNER_PID and MIB_TCP6ROW_OWNER_PID have different address/port layouts.
            var rowSize = ipv6 ? 56 : 24;
            var count = Math.Min(Marshal.ReadInt32(buffer), (size - sizeof(uint)) / rowSize);
            for (var index = 0; index < count; index++)
            {
                var row = IntPtr.Add(buffer, sizeof(uint) + index * rowSize);
                var portOffset = ipv6 ? 20 : 8;
                var localPort = (Marshal.ReadByte(row, portOffset) << 8) | Marshal.ReadByte(row, portOffset + 1);
                if (localPort == port)
                {
                    var bytes = new byte[ipv6 ? 16 : 4];
                    Marshal.Copy(IntPtr.Add(row, ipv6 ? 0 : 4), bytes, 0, bytes.Length);
                    var localAddress = new IPAddress(bytes);
                    if (localAddress.Equals(address) || localAddress.Equals(ipv6 ? IPAddress.IPv6Any : IPAddress.Any))
                    {
                        owners.Add(Marshal.ReadInt32(row, ipv6 ? 52 : 20));
                    }
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return owners;
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool sort,
        int family, int tableClass, uint reserved);
}
