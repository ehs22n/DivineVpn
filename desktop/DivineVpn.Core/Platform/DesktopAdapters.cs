using System.Diagnostics;
using System.IO.Compression;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using DivineVpn.Core.Engine;
using DivineVpn.Core.Models;
using DivineVpn.Core.Services;
using Microsoft.Win32;

namespace DivineVpn.Core.Platform;

public sealed class DesktopSystemProxyAdapter : ISystemProxyAdapter
{
    private const int InternetOptionSettingsChanged = 39;
    private const int InternetOptionRefresh = 37;
    private readonly string _lockFilePath;

    public DesktopSystemProxyAdapter(StorageService storage)
    {
        _lockFilePath = Path.Combine(storage.DataDirectory, "proxy-active.lock");
    }

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    public void RecoverOrphanedProxy()
    {
        if (File.Exists(_lockFilePath))
        {
            ClearProxy();
        }
    }

    public void SetProxy(string host, int port, IReadOnlyList<BypassDomainRule> bypassDomains)
    {
        try
        {
            File.WriteAllText(_lockFilePath, $"{host}:{port}");
        }
        catch { }

        if (OperatingSystem.IsWindows())
            SetWindowsProxy(host, port, bypassDomains);
        else if (OperatingSystem.IsLinux())
            SetLinuxProxy(host, port, bypassDomains);
    }

    public void ClearProxy()
    {
        try
        {
            if (File.Exists(_lockFilePath)) File.Delete(_lockFilePath);
        }
        catch { }

        if (OperatingSystem.IsWindows())
            ClearWindowsProxy();
        else if (OperatingSystem.IsLinux())
            ClearLinuxProxy();
    }

    [SupportedOSPlatform("windows")]
    private static void SetWindowsProxy(string host, int port, IReadOnlyList<BypassDomainRule> bypassDomains)
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", writable: true);
        if (key == null) return;

        var overrides = new List<string>
        {
            "localhost", "127.*", "10.*", "172.16.*", "172.17.*", "172.18.*", "172.19.*",
            "172.20.*", "172.21.*", "172.22.*", "172.23.*", "172.24.*", "172.25.*",
            "172.26.*", "172.27.*", "172.28.*", "172.29.*", "172.30.*", "172.31.*",
            "192.168.*", "*.ir", "<local>"
        };

        foreach (var rule in bypassDomains.Where(d => d.Enabled && !string.IsNullOrWhiteSpace(d.Pattern)))
        {
            overrides.Add(rule.Pattern);
            if (rule.IncludeSubdomains)
                overrides.Add($"*.{rule.Pattern}");
        }

        key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
        key.SetValue("ProxyServer", $"{host}:{port}", RegistryValueKind.String);
        key.SetValue("ProxyOverride", string.Join(';', overrides.Distinct()), RegistryValueKind.String);

        InternetSetOption(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
        InternetSetOption(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);
    }

    [SupportedOSPlatform("windows")]
    private static void ClearWindowsProxy()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", writable: true);
            if (key == null) return;

            key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
            InternetSetOption(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);
        }
        catch { }
    }

    private static void SetLinuxProxy(string host, int port, IReadOnlyList<BypassDomainRule> bypassDomains)
    {
        var ignore = new List<string> { "'localhost'", "'127.0.0.0/8'", "'::1'", "'10.0.0.0/8'", "'192.168.0.0/16'", "'*.ir'" };
        foreach (var rule in bypassDomains.Where(d => d.Enabled && !string.IsNullOrWhiteSpace(d.Pattern)))
        {
            ignore.Add($"'{rule.Pattern}'");
            if (rule.IncludeSubdomains)
                ignore.Add($"'*.{rule.Pattern}'");
        }

        TryRun("gsettings", "set org.gnome.system.proxy mode 'manual'");
        TryRun("gsettings", $"set org.gnome.system.proxy.http host '{host}'");
        TryRun("gsettings", $"set org.gnome.system.proxy.http port {port}");
        TryRun("gsettings", $"set org.gnome.system.proxy.https host '{host}'");
        TryRun("gsettings", $"set org.gnome.system.proxy.https port {port}");
        TryRun("gsettings", $"set org.gnome.system.proxy.socks host '{host}'");
        TryRun("gsettings", $"set org.gnome.system.proxy.socks port {port}");
        TryRun("gsettings", $"set org.gnome.system.proxy ignore-hosts \"[{string.Join(", ", ignore.Distinct())}]\"");

        var kwrite = CommandExists("kwriteconfig6") ? "kwriteconfig6" : (CommandExists("kwriteconfig5") ? "kwriteconfig5" : null);
        if (kwrite != null)
        {
            TryRun(kwrite, "--file kioslaverc --group \"Proxy Settings\" --key ProxyType 1");
            TryRun(kwrite, $"--file kioslaverc --group \"Proxy Settings\" --key httpProxy \"http://{host}:{port}\"");
            TryRun(kwrite, $"--file kioslaverc --group \"Proxy Settings\" --key httpsProxy \"http://{host}:{port}\"");
            TryRun(kwrite, $"--file kioslaverc --group \"Proxy Settings\" --key socksProxy \"socks://{host}:{port}\"");
        }
    }

    private static void ClearLinuxProxy()
    {
        TryRun("gsettings", "set org.gnome.system.proxy mode 'none'");
        var kwrite = CommandExists("kwriteconfig6") ? "kwriteconfig6" : (CommandExists("kwriteconfig5") ? "kwriteconfig5" : null);
        if (kwrite != null)
        {
            TryRun(kwrite, "--file kioslaverc --group \"Proxy Settings\" --key ProxyType 0");
        }
    }

    private static bool CommandExists(string cmd)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("which", cmd)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            p?.WaitForExit(1500);
            return p?.ExitCode == 0;
        }
        catch { return false; }
    }

    private static void TryRun(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            p?.WaitForExit(2000);
        }
        catch { }
    }
}

public sealed class DesktopCoreProcessRunner : ICoreProcessRunner
{
    private readonly StorageService _storage;
    private Process? _process;
    private bool _runningElevated;
    private readonly object _lock = new();

    public event Action<string>? LogReceived;
    public event Action<int>? Exited;

    public bool IsRunning
    {
        get { lock (_lock) { return _process != null && !_process.HasExited; } }
    }

    public DesktopCoreProcessRunner(StorageService storage)
    {
        _storage = storage;
    }

    public string? FindCoreExecutable()
    {
        var exeName = OperatingSystem.IsWindows() ? "sing-box.exe" : "sing-box";
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var rid = OperatingSystem.IsWindows() ? $"win-{arch}" : (OperatingSystem.IsLinux() ? $"linux-{arch}" : $"other-{arch}");

        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, exeName),
            Path.Combine(AppContext.BaseDirectory, "core", exeName),
            Path.Combine(_storage.DataDirectory, "core", exeName),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "core-bin", rid, exeName)),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "core-bin", rid, exeName)),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "core-bin", rid, exeName))
        };

        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                EnsureLinuxExecutable(path);
                return path;
            }
        }
        return null;
    }

    public async Task<string> DownloadCoreAsync(Action<string>? progress = null, CancellationToken ct = default)
    {
        const string version = "1.14.7";
        var coreDir = Path.Combine(_storage.DataDirectory, "core");
        Directory.CreateDirectory(coreDir);

        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64";
        var (assetName, exeName) = OperatingSystem.IsWindows()
            ? ($"sing-box-{version}-windows-{arch}.zip", "sing-box.exe")
            : ($"sing-box-{version}-linux-{arch}.tar.gz", "sing-box");

        var url = $"https://github.com/SagerNet/sing-box/releases/download/v{version}/{assetName}";
        progress?.Invoke($"Downloading {assetName}…");

        var tempArchive = Path.Combine(coreDir, assetName);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DivineVpn/1.0");
        await using (var stream = await http.GetStreamAsync(url, ct))
        await using (var fs = File.Create(tempArchive))
        {
            await stream.CopyToAsync(fs, ct);
        }

        progress?.Invoke("Extracting sing-box binary…");
        var targetExe = Path.Combine(coreDir, exeName);
        var extractDir = Path.Combine(coreDir, "tmp_extract");
        if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
        Directory.CreateDirectory(extractDir);

        if (assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            ZipFile.ExtractToDirectory(tempArchive, extractDir, true);
        else
        {
            using var tp = Process.Start(new ProcessStartInfo("tar", $"-xzf \"{tempArchive}\" -C \"{extractDir}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (tp != null) await tp.WaitForExitAsync(ct);
        }

        var found = Directory.GetFiles(extractDir, exeName, SearchOption.AllDirectories).FirstOrDefault()
                    ?? throw new FileNotFoundException("Extracted sing-box binary not found.");

        File.Copy(found, targetExe, true);
        EnsureLinuxExecutable(targetExe);

        try { File.Delete(tempArchive); Directory.Delete(extractDir, true); } catch { }
        progress?.Invoke($"Installed sing-box v{version}");
        return targetExe;
    }

    public async Task<(bool Ok, string Message)> StartAsync(string corePath, string configPath, bool tunMode)
    {
        Stop();

        var checkPsi = new ProcessStartInfo(corePath, $"check -c \"{configPath}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using (var checkProc = Process.Start(checkPsi))
        {
            if (checkProc != null)
            {
                var err = await checkProc.StandardError.ReadToEndAsync();
                await checkProc.WaitForExitAsync();
                if (checkProc.ExitCode != 0)
                    return (false, $"Config validation failed: {err}");
            }
        }

        if (tunMode && OperatingSystem.IsWindows() && !IsWindowsAdministrator())
        {
            _runningElevated = true;
            var p = Process.Start(new ProcessStartInfo(corePath, $"run -c \"{configPath}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            }) ?? throw new InvalidOperationException("Failed to start elevated TUN process.");
            AttachProcess(p, redirectOutput: false);
            return (true, "Started elevated TUN mode");
        }

        if (tunMode && OperatingSystem.IsLinux() && Environment.UserName != "root")
        {
            _runningElevated = true;
            var p = Process.Start(new ProcessStartInfo("pkexec", $"\"{corePath}\" run -c \"{configPath}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }) ?? throw new InvalidOperationException("Failed to start pkexec TUN process.");
            AttachProcess(p, redirectOutput: true);
            return (true, "Started Linux TUN mode");
        }

        _runningElevated = false;
        var proc = Process.Start(new ProcessStartInfo(corePath, $"run -c \"{configPath}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Failed to start sing-box process.");
        AttachProcess(proc, redirectOutput: true);
        return (true, "Started");
    }

    private void AttachProcess(Process proc, bool redirectOutput)
    {
        lock (_lock) { _process = proc; }
        proc.EnableRaisingEvents = true;
        proc.Exited += (_, _) => Exited?.Invoke(proc.ExitCode);

        if (redirectOutput)
        {
            proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) LogReceived?.Invoke(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) LogReceived?.Invoke(e.Data); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }
    }

    public void Stop()
    {
        Process? proc;
        lock (_lock)
        {
            proc = _process;
            _process = null;
        }
        if (proc == null) return;
        try
        {
            if (!proc.HasExited)
            {
                if (_runningElevated && OperatingSystem.IsWindows())
                {
                    try { proc.Kill(true); }
                    catch
                    {
                        Process.Start(new ProcessStartInfo("taskkill", $"/PID {proc.Id} /F /T")
                        {
                            UseShellExecute = true,
                            Verb = "runas",
                            WindowStyle = ProcessWindowStyle.Hidden
                        });
                    }
                }
                else
                {
                    proc.Kill(true);
                }
                proc.WaitForExit(2000);
            }
        }
        catch { }
        finally { proc.Dispose(); }
    }

    private static void EnsureLinuxExecutable(string path)
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("chmod", $"+x \"{path}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            });
            p?.WaitForExit(1500);
        }
        catch { }
    }

    internal static bool IsWindowsAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public void Dispose() => Stop();
}

public sealed class DesktopNetworkChangeSource : INetworkChangeSource
{
    public event Action? NetworkChanged;

    public DesktopNetworkChangeSource()
    {
        NetworkChange.NetworkAddressChanged += OnChanged;
        NetworkChange.NetworkAvailabilityChanged += OnAvailabilityChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => NetworkChanged?.Invoke();
    private void OnAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => NetworkChanged?.Invoke();

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnAvailabilityChanged;
    }
}

public sealed class DesktopProcessDiscovery : IProcessDiscoveryService
{
    private static readonly HashSet<string> SystemNoise = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost", "csrss", "smss", "wininit", "services", "lsass", "dwm", "conhost",
        "fontdrvhost", "sihost", "ctfmon", "taskhostw", "runtimebroker", "searchindexer",
        "sing-box", "DivineVpn", "idle", "system", "registry"
    };

    public IReadOnlyList<RunningAppEntry> GetRunningApps()
    {
        var seen = new Dictionary<string, RunningAppEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (SystemNoise.Contains(proc.ProcessName)) continue;
                var exeName = OperatingSystem.IsWindows() ? $"{proc.ProcessName}.exe" : proc.ProcessName;
                if (seen.ContainsKey(exeName)) continue;

                string? fullPath = null;
                try { fullPath = proc.MainModule?.FileName; } catch { }

                var title = !string.IsNullOrWhiteSpace(proc.MainWindowTitle)
                    ? $"{proc.ProcessName} — {proc.MainWindowTitle}"
                    : proc.ProcessName;

                seen[exeName] = new RunningAppEntry
                {
                    ProcessName = exeName,
                    DisplayName = title,
                    ExecutablePath = fullPath
                };
            }
            catch { }
            finally { proc.Dispose(); }
        }

        return seen.Values
            .OrderBy(a => a.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

public sealed class DesktopKillSwitchAdapter : IKillSwitchAdapter
{
    private const string WinRulePrefix = "DivineVpn_KillSwitch_";
    private const string LinuxChain = "DIVINEVPN_KS";
    private readonly string _lockFilePath;

    public bool IsArmed { get; private set; }

    public DesktopKillSwitchAdapter(StorageService storage)
    {
        _lockFilePath = Path.Combine(storage.DataDirectory, "killswitch-active.lock");
    }

    public void RecoverOrphanedLock()
    {
        if (File.Exists(_lockFilePath))
        {
            Disarm();
        }
    }

    public void Arm(string? allowedServerIp, bool tunMode)
    {
        IsArmed = true;
        try { File.WriteAllText(_lockFilePath, $"{DateTime.UtcNow:O}|{allowedServerIp ?? ""}"); } catch { }

        if (!tunMode) return;

        if (OperatingSystem.IsWindows() && DesktopCoreProcessRunner.IsWindowsAdministrator())
        {
            ArmWindowsFirewall(allowedServerIp);
        }
        else if (OperatingSystem.IsLinux() && Environment.UserName == "root")
        {
            ArmLinuxIptables(allowedServerIp);
        }
    }

    public void Disarm()
    {
        IsArmed = false;
        try
        {
            if (File.Exists(_lockFilePath)) File.Delete(_lockFilePath);
        }
        catch { }

        if (OperatingSystem.IsWindows() && DesktopCoreProcessRunner.IsWindowsAdministrator())
        {
            DisarmWindowsFirewall();
        }
        else if (OperatingSystem.IsLinux() && Environment.UserName == "root")
        {
            DisarmLinuxIptables();
        }
    }

    private static void ArmWindowsFirewall(string? allowedServerIp)
    {
        DisarmWindowsFirewall();
        RunCmd("netsh", $"advfirewall firewall add rule name=\"{WinRulePrefix}AllowLan\" dir=out action=allow remoteip=127.0.0.0/8,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16");
        if (!string.IsNullOrWhiteSpace(allowedServerIp) && System.Net.IPAddress.TryParse(allowedServerIp, out _))
        {
            RunCmd("netsh", $"advfirewall firewall add rule name=\"{WinRulePrefix}AllowServer\" dir=out action=allow remoteip={allowedServerIp}");
        }
        RunCmd("netsh", $"advfirewall firewall add rule name=\"{WinRulePrefix}BlockAll\" dir=out action=block remoteip=any");
    }

    private static void DisarmWindowsFirewall()
    {
        foreach (var suffix in new[] { "AllowLan", "AllowServer", "BlockAll" })
        {
            RunCmd("netsh", $"advfirewall firewall delete rule name=\"{WinRulePrefix}{suffix}\"");
        }
    }

    private static void ArmLinuxIptables(string? allowedServerIp)
    {
        DisarmLinuxIptables();
        RunCmd("iptables", $"-N {LinuxChain}");
        RunCmd("iptables", $"-A {LinuxChain} -o lo -j ACCEPT");
        RunCmd("iptables", $"-A {LinuxChain} -o tun+ -j ACCEPT");
        RunCmd("iptables", $"-A {LinuxChain} -d 10.0.0.0/8 -j ACCEPT");
        RunCmd("iptables", $"-A {LinuxChain} -d 172.16.0.0/12 -j ACCEPT");
        RunCmd("iptables", $"-A {LinuxChain} -d 192.168.0.0/16 -j ACCEPT");
        if (!string.IsNullOrWhiteSpace(allowedServerIp) && System.Net.IPAddress.TryParse(allowedServerIp, out _))
        {
            RunCmd("iptables", $"-A {LinuxChain} -d {allowedServerIp} -j ACCEPT");
        }
        RunCmd("iptables", $"-A {LinuxChain} -j DROP");
        RunCmd("iptables", $"-I OUTPUT 1 -j {LinuxChain}");
    }

    private static void DisarmLinuxIptables()
    {
        RunCmd("iptables", $"-D OUTPUT -j {LinuxChain}");
        RunCmd("iptables", $"-F {LinuxChain}");
        RunCmd("iptables", $"-X {LinuxChain}");
    }

    private static void RunCmd(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            p?.WaitForExit(3000);
        }
        catch { }
    }
}
