using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DivineVpn.Core.Models;
using DivineVpn.Core.Parsers;
using Microsoft.Data.Sqlite;

namespace DivineVpn.Core.Services;

public sealed class SubscriptionFetchResult
{
    public SubscriptionGroup Group { get; set; } = new();
    public List<ServerProfile> Profiles { get; set; } = new();
}

public sealed class SubscriptionService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    static SubscriptionService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("sing-box/1.14.7 DivineVpn/1.0");
    }

    public async Task<SubscriptionFetchResult> FetchAsync(string url, string? existingId = null, string? customName = null, CancellationToken ct = default)
    {
        var cleanUrl = url.Trim();
        var uri = new Uri(cleanUrl);
        HttpResponseMessage resp;
        try
        {
            resp = await Http.GetAsync(cleanUrl, ct);
        }
        catch (Exception) when (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) && !IPAddress.TryParse(uri.Host, out _))
        {
            // Fallback for SNI-based DPI blocks: connect directly to the resolved server IP (no blocked SNI) while preserving Host header.
            var addrs = await Dns.GetHostAddressesAsync(uri.Host, ct);
            var ip = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                     ?? addrs.FirstOrDefault();
            if (ip == null) throw;
            var ipBuilder = new UriBuilder(uri) { Host = ip.ToString() };
            using var req = new HttpRequestMessage(HttpMethod.Get, ipBuilder.Uri);
            req.Headers.TryAddWithoutValidation("X-Forwarded-Host", uri.Host);
            resp = await Http.SendAsync(req, ct);
        }

        using (resp)
        {
            resp.EnsureSuccessStatusCode();
            var body = await resp.Content.ReadAsStringAsync(ct);

            var group = new SubscriptionGroup
            {
                Id = existingId ?? Guid.NewGuid().ToString("N"),
                Url = cleanUrl,
                Name = !string.IsNullOrWhiteSpace(customName) ? customName.Trim() : ExtractTitle(resp) ?? uri.Host,
                LastUpdated = DateTime.UtcNow
            };

            if (resp.Headers.TryGetValues("subscription-userinfo", out var infoVals))
            {
                var rawInfo = string.Join(";", infoVals);
                group.UploadBytes = ParseInfoField(rawInfo, "upload");
                group.DownloadBytes = ParseInfoField(rawInfo, "download");
                group.TotalBytes = ParseInfoField(rawInfo, "total");
                group.ExpireTimestamp = ParseInfoField(rawInfo, "expire");
            }

            var profiles = ShareLinkParser.ParseMany(body, group.Id);
            return new SubscriptionFetchResult { Group = group, Profiles = profiles };
        }
    }

    private static string? ExtractTitle(HttpResponseMessage resp)
    {
        if (resp.Headers.TryGetValues("profile-title", out var vals))
        {
            var raw = vals.FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                if (raw.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
                    return ShareLinkParser.TryDecodeBase64(raw["base64:".Length..]) ?? raw;
                return Uri.UnescapeDataString(raw);
            }
        }
        return null;
    }

    private static long? ParseInfoField(string raw, string key)
    {
        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            if (part[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(part[(eq + 1)..].Trim(), out var v))
                return v;
        }
        return null;
    }
}

public static class NetworkDiagnosticsService
{
    public static async Task<Dictionary<string, string[]>> ResolveServerHostsAsync(
        IEnumerable<ServerProfile> profiles,
        int timeoutMs = 1500,
        CancellationToken ct = default)
    {
        var hosts = profiles
            .Select(p => p.Server?.Trim() ?? string.Empty)
            .Where(h => !string.IsNullOrWhiteSpace(h) && !IPAddress.TryParse(h, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        if (hosts.Count == 0) return result;

        var tasks = hosts.Select(async host =>
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeoutMs);
                var addrs = await Dns.GetHostAddressesAsync(host, cts.Token);
                var ipv4 = addrs
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                    .Select(a => a.ToString())
                    .Distinct()
                    .ToArray();
                if (ipv4.Length > 0) return (host, ipv4);

                var any = addrs
                    .Where(a => !IPAddress.IsLoopback(a))
                    .Select(a => a.ToString())
                    .Distinct()
                    .ToArray();
                return (host, any);
            }
            catch
            {
                return (host, Array.Empty<string>());
            }
        });

        foreach (var (host, ips) in await Task.WhenAll(tasks))
        {
            if (ips.Length > 0) result[host] = ips;
        }
        return result;
    }

    public static string? GetPhysicalDnsServer()
    {
        try
        {
            var candidates = new List<(int Score, string Ip)>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet))
                    continue;

                var desc = $"{nic.Name} {nic.Description}".ToLowerInvariant();
                if (desc.Contains("wintun") || desc.Contains("tunnel") || desc.Contains("tap") ||
                    desc.Contains("hyper-v") || desc.Contains("wsl") || desc.Contains("vmware") ||
                    desc.Contains("virtualbox") || desc.Contains("bluetooth") || desc.Contains("vpn"))
                    continue;

                var props = nic.GetIPProperties();
                bool hasGw = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(g.Address));
                foreach (var dns in props.DnsAddresses)
                {
                    if (dns.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(dns)) continue;
                    var bytes = dns.GetAddressBytes();
                    // Ignore APIPA (169.254.x.x) and TEST-NET virtual ranges (198.51.100.x)
                    if (bytes[0] == 169 && bytes[1] == 254) continue;
                    if (bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100) continue;
                    candidates.Add((hasGw ? 0 : 1, dns.ToString()));
                }
            }
            return candidates.OrderBy(c => c.Score).Select(c => c.Ip).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    public static int FindAvailablePort(int preferredPort)
    {
        for (int candidate = preferredPort; candidate < preferredPort + 25; candidate++)
        {
            if (CanBindLoopback(candidate)) return candidate;
        }
        try
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }
        catch
        {
            return preferredPort;
        }
    }

    public static int FindAvailablePortPair(int preferredPort)
    {
        for (int candidate = preferredPort; candidate < preferredPort + 25; candidate++)
        {
            if (CanBindLoopback(candidate) && CanBindLoopback(candidate + 1))
                return candidate;
        }
        return FindAvailablePort(preferredPort);
    }

    private static bool CanBindLoopback(int port)
    {
        if (port is < 1024 or > 65535) return false;
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public static class PingService
{
    public static async Task<int> TcpPingAsync(string host, int port, int timeoutMs = 3500, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host) || port <= 0) return -1;
        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            var sw = Stopwatch.StartNew();
            await client.ConnectAsync(host, port, cts.Token);
            sw.Stop();
            return (int)Math.Max(1, sw.ElapsedMilliseconds);
        }
        catch { return -1; }
    }

    public static async Task<int> TestHttpProxyDelayAsync(int proxyPort, int timeoutMs = 5000, CancellationToken ct = default)
    {
        if (proxyPort <= 0) return -1;
        try
        {
            using var handler = new HttpClientHandler
            {
                Proxy = new WebProxy($"http://127.0.0.1:{proxyPort}"),
                UseProxy = true
            };
            using var http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMilliseconds(Math.Max(1500, timeoutMs))
            };
            var sw = Stopwatch.StartNew();
            using var resp = await http.GetAsync("http://connectivitycheck.gstatic.com/generate_204", ct);
            sw.Stop();
            return resp.IsSuccessStatusCode || (int)resp.StatusCode == 204
                ? (int)Math.Max(1, sw.ElapsedMilliseconds)
                : -1;
        }
        catch { return -1; }
    }

    public static async Task PingAllAsync(IEnumerable<ServerProfile> profiles, Action<ServerProfile, int>? onResult = null, CancellationToken ct = default)
    {
        using var sem = new SemaphoreSlim(12);
        var tasks = profiles.Select(async p =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var rtt = await TcpPingAsync(p.Server, p.Port, 3500, ct);
                p.LatencyMs = rtt;
                onResult?.Invoke(p, rtt);
            }
            finally { sem.Release(); }
        });
        await Task.WhenAll(tasks);
    }
}

public sealed class TrafficSnapshot
{
    public long UpBytesPerSec { get; set; }
    public long DownBytesPerSec { get; set; }
    public long TotalUpBytes { get; set; }
    public long TotalDownBytes { get; set; }
    public int ActiveConnections { get; set; }
}

public sealed class ClashApiClient
{
    // sing-box holds the delay call open until the probe finishes. A 4s client
    // timeout aborts a 5s probe and the desktop watchdog treats that as a dead tunnel.
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<bool> IsReadyAsync(int clashPort, CancellationToken ct = default)
    {
        try
        {
            return await SendOkAsync(HttpMethod.Get, $"http://127.0.0.1:{clashPort}/version", 2000, ct);
        }
        catch { return false; }
    }

    public async Task<int> TestProxyDelayAsync(int clashPort, string tag = "proxy", int timeoutMs = 5000, CancellationToken ct = default)
    {
        try
        {
            var url = $"http://127.0.0.1:{clashPort}/proxies/{Uri.EscapeDataString(tag)}/delay?timeout={timeoutMs}&url=http://connectivitycheck.gstatic.com/generate_204";
            var json = await GetStringAsync(url, timeoutMs + 2500, ct);
            if (string.IsNullOrWhiteSpace(json)) return -1;
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("delay", out var delayEl) && delayEl.TryGetInt32(out var ms))
                return ms;
        }
        catch { }
        return -1;
    }

    public async Task<bool> CloseAllConnectionsAsync(int clashPort, CancellationToken ct = default)
    {
        try
        {
            return await SendOkAsync(HttpMethod.Delete, $"http://127.0.0.1:{clashPort}/connections", 3000, ct);
        }
        catch { return false; }
    }

    public async Task<TrafficSnapshot?> GetTrafficSnapshotAsync(int clashPort, CancellationToken ct = default)
    {
        try
        {
            var connJson = await GetStringAsync($"http://127.0.0.1:{clashPort}/connections", 3000, ct);
            if (string.IsNullOrWhiteSpace(connJson)) return null;
            using var doc = JsonDocument.Parse(connJson);
            var root = doc.RootElement;
            long upTotal = root.TryGetProperty("uploadTotal", out var u) ? u.GetInt64() : 0;
            long downTotal = root.TryGetProperty("downloadTotal", out var d) ? d.GetInt64() : 0;
            int count = root.TryGetProperty("connections", out var arr) && arr.ValueKind == JsonValueKind.Array
                ? arr.GetArrayLength()
                : 0;

            return new TrafficSnapshot
            {
                TotalUpBytes = upTotal,
                TotalDownBytes = downTotal,
                ActiveConnections = count
            };
        }
        catch { return null; }
    }

    private async Task<string?> GetStringAsync(string url, int timeoutMs, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Math.Max(1000, timeoutMs));
        using var resp = await _http.GetAsync(url, timeoutCts.Token);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsStringAsync(timeoutCts.Token);
    }

    private async Task<bool> SendOkAsync(HttpMethod method, string url, int timeoutMs, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Math.Max(1000, timeoutMs));
        using var req = new HttpRequestMessage(method, url);
        using var resp = await _http.SendAsync(req, timeoutCts.Token);
        return resp.IsSuccessStatusCode;
    }
}

public sealed class UpdateCheckService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/ehs22n/DivineVpn/releases/latest";
    private const string ReleasesWebPage = "https://github.com/ehs22n/DivineVpn/releases/latest";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static readonly HttpClient DownloadHttp = new() { Timeout = TimeSpan.FromMinutes(10) };

    static UpdateCheckService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("DivineVpn-Updater/1.0");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        DownloadHttp.DefaultRequestHeaders.UserAgent.ParseAdd("DivineVpn-Updater/1.0");
    }

    public static string GetCurrentAppVersion()
    {
        var entry = Assembly.GetEntryAssembly();
        var info = entry?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plusIdx = info.IndexOf('+');
            var clean = (plusIdx > 0 ? info[..plusIdx] : info).TrimStart('v', 'V');
            if (Version.TryParse(NormalizeThreePart(clean), out _))
                return clean;
        }
        var v = entry?.GetName().Version;
        return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "1.0.0";
    }

    public async Task<UpdateInfo?> CheckForUpdateAsync(string? currentVersionOverride = null, CancellationToken ct = default)
    {
        var currentVerStr = string.IsNullOrWhiteSpace(currentVersionOverride)
            ? GetCurrentAppVersion()
            : currentVersionOverride.TrimStart('v', 'V');

        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? "") : "";
            var cleanRemote = tagName.Trim().TrimStart('v', 'V');
            if (string.IsNullOrWhiteSpace(cleanRemote)) return null;

            var htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? (urlEl.GetString() ?? ReleasesWebPage) : ReleasesWebPage;
            var body = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? "") : "";

            string? assetUrl = null;
            string? assetName = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                var expectedToken = OperatingSystem.IsWindows() ? "win-x64" : (OperatingSystem.IsLinux() ? "linux-x64" : "");
                var preferInstallerExe = OperatingSystem.IsWindows() &&
                    File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));
                string? exeUrl = null;
                string? exeName = null;
                string? archiveUrl = null;
                string? archiveName = null;
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    var dl = a.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(expectedToken) ||
                        !name.Contains(expectedToken, StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(dl))
                    {
                        continue;
                    }

                    if (OperatingSystem.IsWindows() && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        exeName = name;
                        exeUrl = dl;
                    }

                    if ((OperatingSystem.IsWindows() && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) ||
                        (OperatingSystem.IsLinux() && name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)))
                    {
                        archiveName = name;
                        archiveUrl = dl;
                    }
                }
                if (preferInstallerExe && exeUrl != null)
                {
                    assetName = exeName;
                    assetUrl = exeUrl;
                }
                else if (archiveUrl != null)
                {
                    assetName = archiveName;
                    assetUrl = archiveUrl;
                }
                else if (exeUrl != null)
                {
                    assetName = exeName;
                    assetUrl = exeUrl;
                }
            }

            var isNewer = CompareVersions(currentVerStr, cleanRemote) < 0;
            return new UpdateInfo
            {
                CurrentVersion = currentVerStr,
                LatestVersion = cleanRemote,
                TagName = tagName,
                ReleaseUrl = htmlUrl,
                AssetDownloadUrl = assetUrl,
                AssetName = assetName,
                ReleaseNotes = body,
                IsUpdateAvailable = isNewer
            };
        }
        catch
        {
            return null;
        }
    }

    public async Task<string?> DownloadAndPrepareWindowsUpdateAsync(
        UpdateInfo info,
        string targetInstallDir,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(info.AssetDownloadUrl))
            return null;

        bool isInstallerExe = info.AssetDownloadUrl.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        bool isZip = info.AssetDownloadUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        if (!isInstallerExe && !isZip) return null;

        var cleanTarget = Path.GetFullPath(targetInstallDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var updateRoot = Path.Combine(Path.GetTempPath(), "DivineVpn-update");
        var stagingDir = Path.Combine(updateRoot, "staging");
        var downloadPath = Path.Combine(updateRoot, isInstallerExe ? "DivineVpn-Setup-win-x64.exe" : "DivineVpn-win-x64.zip");

        if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true);
        Directory.CreateDirectory(stagingDir);
        if (File.Exists(downloadPath)) File.Delete(downloadPath);

        progress?.Report($"Downloading DivineVpn v{info.LatestVersion}…");
        using (var resp = await DownloadHttp.GetAsync(info.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(downloadPath);
            var buffer = new byte[65536];
            long received = 0;
            int lastReportedPct = -1;

            while (true)
            {
                var read = await src.ReadAsync(buffer, ct);
                if (read <= 0) break;
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;

                if (totalBytes > 0)
                {
                    var pct = (int)(received * 100L / totalBytes);
                    if (pct != lastReportedPct && (pct % 5 == 0 || pct == 100))
                    {
                        lastReportedPct = pct;
                        progress?.Report($"Downloading v{info.LatestVersion}… {pct}%");
                    }
                }
            }
        }

        var scriptPath = Path.Combine(updateRoot, "apply-update.cmd");
        if (isInstallerExe)
        {
            var exeScript = $"""
                @echo off
                setlocal
                timeout /t 2 /nobreak >nul
                taskkill /F /IM sing-box.exe >nul 2>&1
                taskkill /F /IM xray.exe >nul 2>&1
                "{downloadPath}" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /DIR="{cleanTarget}"
                if exist "{cleanTarget}\DivineVpn.exe" (
                    start "" "{cleanTarget}\DivineVpn.exe"
                )
                exit /b 0
                """;
            await File.WriteAllTextAsync(scriptPath, exeScript, Encoding.ASCII, ct);
            return scriptPath;
        }

        progress?.Report($"Extracting DivineVpn v{info.LatestVersion}…");
        ZipFile.ExtractToDirectory(downloadPath, stagingDir, overwriteFiles: true);

        var sourceCopyDir = stagingDir;
        if (!File.Exists(Path.Combine(sourceCopyDir, "DivineVpn.exe")))
        {
            var nested = Directory.GetDirectories(stagingDir)
                .FirstOrDefault(d => File.Exists(Path.Combine(d, "DivineVpn.exe")));
            if (nested != null) sourceCopyDir = nested;
        }

        if (!File.Exists(Path.Combine(sourceCopyDir, "DivineVpn.exe")))
        {
            throw new InvalidOperationException("Downloaded archive did not contain DivineVpn.exe.");
        }

        var script = $"""
            @echo off
            setlocal
            set "SRC={sourceCopyDir}"
            set "DST={cleanTarget}"
            timeout /t 2 /nobreak >nul
            taskkill /F /IM sing-box.exe >nul 2>&1
            taskkill /F /IM xray.exe >nul 2>&1
            robocopy "%SRC%" "%DST%" /E /R:8 /W:1 /NP /NFL /NDL >nul
            if %errorlevel% GEQ 8 (
                xcopy "%SRC%\*" "%DST%\" /E /Y /I /Q >nul
            )
            start "" "%DST%\DivineVpn.exe"
            exit /b 0
            """;
        await File.WriteAllTextAsync(scriptPath, script, Encoding.ASCII, ct);
        return scriptPath;
    }

    public static int CompareVersions(string current, string remote)
    {
        var cleanCurrent = StripBuildAndPrefix(current);
        var cleanRemote = StripBuildAndPrefix(remote);

        var (cCore, cPre) = SplitCoreAndPreRelease(cleanCurrent);
        var (rCore, rPre) = SplitCoreAndPreRelease(cleanRemote);

        if (Version.TryParse(NormalizeThreePart(cCore), out var cVer) &&
            Version.TryParse(NormalizeThreePart(rCore), out var rVer))
        {
            var coreCmp = cVer.CompareTo(rVer);
            if (coreCmp != 0) return coreCmp;

            if (string.IsNullOrEmpty(cPre) && !string.IsNullOrEmpty(rPre)) return 1;
            if (!string.IsNullOrEmpty(cPre) && string.IsNullOrEmpty(rPre)) return -1;
            return string.Compare(cPre, rPre, StringComparison.OrdinalIgnoreCase);
        }
        return string.Compare(cleanCurrent, cleanRemote, StringComparison.OrdinalIgnoreCase);
    }

    private static string StripBuildAndPrefix(string? v)
    {
        var s = (v ?? "").Trim().TrimStart('v', 'V');
        var plus = s.IndexOf('+');
        return plus > 0 ? s[..plus] : s;
    }

    private static (string Core, string Pre) SplitCoreAndPreRelease(string v)
    {
        var dash = v.IndexOf('-');
        return dash > 0 ? (v[..dash], v[(dash + 1)..]) : (v, "");
    }

    private static string NormalizeThreePart(string v)
    {
        var dash = v.IndexOf('-');
        var core = dash > 0 ? v[..dash] : v;
        var parts = core.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "0.0.0",
            1 => $"{parts[0]}.0.0",
            2 => $"{parts[0]}.{parts[1]}.0",
            _ => $"{parts[0]}.{parts[1]}.{parts[2]}"
        };
    }
}

public sealed class StorageService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public string DataDirectory { get; }
    public string DatabasePath { get; }
    public string LegacyJsonPath { get; }
    public string ActiveConfigPath { get; }

    public StorageService(string? customDataDirectory = null)
    {
        DataDirectory = customDataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DivineVpn");
        Directory.CreateDirectory(DataDirectory);
        DatabasePath = Path.Combine(DataDirectory, "DivineVpn.db");
        LegacyJsonPath = Path.Combine(DataDirectory, "state.json");
        ActiveConfigPath = Path.Combine(DataDirectory, "active-config.json");
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        conn.Open();
        return conn;
    }

    private bool _initialized;

    public void EnsureInitialized()
    {
        if (_initialized) return;

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS profiles (
                id TEXT PRIMARY KEY,
                sort_order INTEGER NOT NULL,
                json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS subscriptions (
                id TEXT PRIMARY KEY,
                sort_order INTEGER NOT NULL,
                json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS bypass_domains (
                id TEXT PRIMARY KEY,
                sort_order INTEGER NOT NULL,
                json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS bypass_apps (
                id TEXT PRIMARY KEY,
                sort_order INTEGER NOT NULL,
                json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
        _initialized = true;

        // Migrate legacy state.json into SQLite once if database is empty
        if (File.Exists(LegacyJsonPath))
        {
            using var checkCmd = conn.CreateCommand();
            checkCmd.CommandText = "SELECT COUNT(*) FROM settings WHERE key = 'app_settings';";
            var count = Convert.ToInt64(checkCmd.ExecuteScalar() ?? 0L);
            if (count == 0)
            {
                try
                {
                    var legacy = JsonSerializer.Deserialize<AppStateData>(File.ReadAllText(LegacyJsonPath));
                    if (legacy != null) Save(legacy);
                }
                catch { }
            }
        }
    }

    public AppStateData Load()
    {
        EnsureInitialized();
        var state = new AppStateData();

        using var conn = OpenConnection();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT value FROM settings WHERE key = 'app_settings' LIMIT 1;";
            var raw = cmd.ExecuteScalar() as string;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                state.Settings = JsonSerializer.Deserialize<AppSettings>(raw) ?? new AppSettings();
            }
        }

        state.Profiles = LoadJsonList<ServerProfile>(conn, "profiles");
        state.Subscriptions = LoadJsonList<SubscriptionGroup>(conn, "subscriptions");
        state.Settings.BypassDomains = LoadJsonList<BypassDomainRule>(conn, "bypass_domains");
        state.Settings.BypassApps = LoadJsonList<BypassAppRule>(conn, "bypass_apps");

        return state;
    }

    public void Save(AppStateData state)
    {
        EnsureInitialized();
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        SaveJsonList(conn, tx, "profiles", state.Profiles, p => p.Id);
        SaveJsonList(conn, tx, "subscriptions", state.Subscriptions, s => s.Id);
        SaveJsonList(conn, tx, "bypass_domains", state.Settings.BypassDomains, d => d.Id);
        SaveJsonList(conn, tx, "bypass_apps", state.Settings.BypassApps, a => a.Id);

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO settings(key, value) VALUES('app_settings', $val);";
            cmd.Parameters.AddWithValue("$val", JsonSerializer.Serialize(state.Settings, JsonOpts));
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public void WriteActiveConfig(string configJson)
    {
        File.WriteAllText(ActiveConfigPath, configJson, new UTF8Encoding(false));
    }

    private static List<T> LoadJsonList<T>(SqliteConnection conn, string table)
    {
        var list = new List<T>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT json FROM {table} ORDER BY sort_order ASC;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var raw = reader.GetString(0);
            var item = JsonSerializer.Deserialize<T>(raw);
            if (item != null) list.Add(item);
        }
        return list;
    }

    private static void SaveJsonList<T>(SqliteConnection conn, SqliteTransaction tx, string table, IReadOnlyList<T> items, Func<T, string> idSelector)
    {
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = $"DELETE FROM {table};";
            del.ExecuteNonQuery();
        }

        for (int i = 0; i < items.Count; i++)
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = $"INSERT INTO {table}(id, sort_order, json) VALUES($id, $ord, $json);";
            ins.Parameters.AddWithValue("$id", idSelector(items[i]));
            ins.Parameters.AddWithValue("$ord", i);
            ins.Parameters.AddWithValue("$json", JsonSerializer.Serialize(items[i]));
            ins.ExecuteNonQuery();
        }
    }
}
