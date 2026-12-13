using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using DivineVpn.Core.Engine;
using DivineVpn.Core.Models;
using Microsoft.Win32;

namespace DivineVpn.Core.Services;

public enum StartupIssueSeverity
{
    Warning,
    Error
}

public sealed record StartupIssue(
    string Code,
    StartupIssueSeverity Severity,
    string Title,
    string Detail);

public sealed class StartupCheckReport
{
    public IReadOnlyList<StartupIssue> Issues { get; init; } = Array.Empty<StartupIssue>();
    public bool HasBlockingErrors => Issues.Any(i => i.Severity == StartupIssueSeverity.Error);
    public bool HasAnyIssues => Issues.Count > 0;
}

/// <summary>
/// Inspects network adapters, running VPN processes, system proxy settings, local ports,
/// and core binaries during Splash startup so conflicts are caught before connecting.
/// </summary>
public static class StartupDiagnosticsService
{
    private static readonly string[] IgnoredVirtualKeywords =
    [
        "loopback", "vethernet", "hyper-v", "wsl", "vmware", "virtualbox", "docker", "bluetooth", "teredo", "isatap"
    ];

    private static readonly string[] VpnAdapterKeywords =
    [
        "hydratunnel", "fsvpnsdk", "wintun", "wireguard", "openvpn", "tap-windows",
        "nordlynx", "proton", "mullvad", "tailscale", "warp", "cloudflare",
        "nekobox", "sing-tun", "clash", "utun", "anyconnect", "cisco", "fortinet",
        "globalprotect", "pulse", "expressvpn", "surfshark", "windscribe", "hotspot"
    ];

    private static readonly string[] ConflictingProcessKeywords =
    [
        "v2rayn", "hiddify", "nekoray", "nekobox", "clash", "mihomo", "flclash",
        "openvpn", "wireguard", "warp-svc", "hotspotshield", "protonvpn",
        "nordvpn", "expressvpn", "surfshark", "windscribe", "sing-box", "xray"
    ];

    public static bool IsVpnAdapterDescriptor(string name, string description, NetworkInterfaceType type)
    {
        var combined = $"{name} {description}".ToLowerInvariant();
        if (IgnoredVirtualKeywords.Any(k => combined.Contains(k, StringComparison.Ordinal)))
            return false;

        if (type is NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
            return true;

        return VpnAdapterKeywords.Any(k => combined.Contains(k, StringComparison.Ordinal));
    }

    public static bool IsConflictingProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        var lower = processName.Trim().ToLowerInvariant();
        if (lower.Contains("divinevpn", StringComparison.Ordinal)) return false;
        return ConflictingProcessKeywords.Any(k => lower == k || lower.Contains(k, StringComparison.Ordinal));
    }

    public static StartupCheckReport RunChecks(AppSettings settings, ICoreProcessRunner coreRunner)
    {
        var issues = new List<StartupIssue>();

        // 1. Conflicting active VPN / Tunnel adapters & physical internet check
        bool hasPhysicalInternetAdapter = false;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                var desc = $"{nic.Name} {nic.Description}".ToLowerInvariant();
                if (IgnoredVirtualKeywords.Any(k => desc.Contains(k, StringComparison.Ordinal)))
                    continue;

                var props = nic.GetIPProperties();
                var validIpv4s = props.UnicastAddresses
                    .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(u.Address))
                    .Select(u => u.Address)
                    .Where(a => { var b = a.GetAddressBytes(); return !(b[0] == 169 && b[1] == 254); })
                    .Select(a => a.ToString())
                    .ToList();

                if (IsVpnAdapterDescriptor(nic.Name, nic.Description, nic.NetworkInterfaceType))
                {
                    if (validIpv4s.Count > 0 || props.GatewayAddresses.Any(g => !IPAddress.IsLoopback(g.Address)))
                    {
                        var ipHint = validIpv4s.Count > 0 ? $" ({string.Join(", ", validIpv4s)})" : string.Empty;
                        issues.Add(new StartupIssue(
                            "EXTERNAL_VPN_ADAPTER",
                            StartupIssueSeverity.Error,
                            "Another VPN connection is active",
                            $"Detected active tunnel adapter \"{nic.Name}\"{ipHint}. Disconnect it to avoid double-tunneling, wrong ping, and connection timeouts."));
                    }
                    continue;
                }

                if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet)
                {
                    bool hasGw = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(g.Address));
                    if (validIpv4s.Count > 0 && hasGw)
                        hasPhysicalInternetAdapter = true;
                }
            }
        }
        catch { }

        // 2. Conflicting running VPN processes
        try
        {
            int selfPid = Environment.ProcessId;
            var hitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (proc.Id == selfPid) continue;
                    if (IsConflictingProcessName(proc.ProcessName))
                        hitNames.Add(proc.ProcessName);
                }
                catch { }
                finally { proc.Dispose(); }
            }

            if (hitNames.Count > 0)
            {
                issues.Add(new StartupIssue(
                    "EXTERNAL_VPN_PROCESS",
                    StartupIssueSeverity.Error,
                    "Another VPN/proxy app is running",
                    $"Running process(es): {string.Join(", ", hitNames.OrderBy(x => x))}. Close other VPN apps before connecting."));
            }
        }
        catch { }

        // 3. External System Proxy check (Windows)
        if (OperatingSystem.IsWindows())
        {
            var extProxy = GetActiveWindowsProxy();
            if (!string.IsNullOrWhiteSpace(extProxy))
            {
                issues.Add(new StartupIssue(
                    "EXTERNAL_SYSTEM_PROXY",
                    StartupIssueSeverity.Warning,
                    "External system proxy is enabled",
                    $"Windows System Proxy is currently set to \"{extProxy}\". Another proxy tool may intercept traffic."));
            }
        }

        // 4. Physical network availability
        if (!hasPhysicalInternetAdapter)
        {
            issues.Add(new StartupIssue(
                "NO_INTERNET_INTERFACE",
                StartupIssueSeverity.Warning,
                "No active physical internet adapter detected",
                "Check your Wi-Fi or Ethernet connection before connecting."));
        }

        // 5. Core binary availability
        var engineLabel = settings.Engine == CoreEngine.Xray ? "xray" : "sing-box";
        if (string.IsNullOrWhiteSpace(coreRunner.FindCoreExecutable(settings.Engine)))
        {
            issues.Add(new StartupIssue(
                "MISSING_CORE",
                StartupIssueSeverity.Error,
                $"{engineLabel} core binary not found",
                $"core/{engineLabel} is missing. You can download it from Settings after continuing."));
        }

        // 6. Local port conflict check
        try
        {
            var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            int clashPort = settings.ClashApiPort > 0 ? settings.ClashApiPort : 19090;
            int mixedPort = settings.MixedPort > 0 ? settings.MixedPort : 10808;
            var busyPorts = new List<int>();
            if (settings.Engine == CoreEngine.SingBox && listeners.Any(ep => ep.Port == clashPort)) busyPorts.Add(clashPort);
            if (listeners.Any(ep => ep.Port == mixedPort)) busyPorts.Add(mixedPort);
            if (settings.Engine == CoreEngine.Xray && listeners.Any(ep => ep.Port == mixedPort + 1)) busyPorts.Add(mixedPort + 1);
            if (busyPorts.Count > 0)
            {
                issues.Add(new StartupIssue(
                    "PORT_IN_USE",
                    StartupIssueSeverity.Warning,
                    "Local proxy port already in use",
                    $"TCP port(s) {string.Join(", ", busyPorts)} are currently bound by another process (possibly another DivineVpn or proxy instance)."));
            }
        }
        catch { }

        return new StartupCheckReport { Issues = issues };
    }

    [SupportedOSPlatform("windows")]
    private static string? GetActiveWindowsProxy()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", writable: false);
            if (key == null) return null;
            var enabled = key.GetValue("ProxyEnable") is int v && v != 0;
            if (!enabled) return null;
            var server = key.GetValue("ProxyServer")?.ToString()?.Trim();
            return string.IsNullOrWhiteSpace(server) ? "(enabled)" : server;
        }
        catch
        {
            return null;
        }
    }
}
