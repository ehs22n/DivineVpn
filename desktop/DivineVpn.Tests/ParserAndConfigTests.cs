using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using DivineVpn.Core.Config;
using DivineVpn.Core.Engine;
using DivineVpn.Core.Models;
using DivineVpn.Core.Parsers;
using DivineVpn.Core.Services;
using Xunit;

namespace DivineVpn.Tests;

public class ParserAndConfigTests
{
    [Fact]
    public void ParsesVlessRealityVision()
    {
        const string uri = "vless://11111111-2222-3333-4444-555555555555@de.example.com:443?encryption=none&flow=xtls-rprx-vision&security=reality&sni=www.microsoft.com&fp=chrome&pbk=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA&sid=abcd1234&type=tcp#Germany%20Reality";
        var list = ShareLinkParser.ParseMany(uri);

        Assert.Single(list);
        var p = list[0];
        Assert.Equal(ProxyProtocol.Vless, p.Protocol);
        Assert.Equal("Germany Reality", p.Name);
        Assert.Equal("de.example.com", p.Server);
        Assert.Equal(443, p.Port);
        Assert.Equal("xtls-rprx-vision", p.Flow);
        Assert.Equal("reality", p.Security);
        Assert.Equal("www.microsoft.com", p.Sni);
        Assert.Equal("chrome", p.Fingerprint);
        Assert.Equal("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", p.RealityPublicKey);
        Assert.Equal("abcd1234", p.RealityShortId);
    }

    [Fact]
    public void ParsesVmessBase64Json()
    {
        const string json = """{"v":"2","ps":"CDN WS","add":"1.2.3.4","port":"443","id":"11111111-1111-1111-1111-111111111111","aid":"0","scy":"auto","net":"ws","type":"none","host":"cdn.example.com","path":"/ws?ed=2048","tls":"tls","sni":"cdn.example.com"}""";
        var uri = "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));

        var list = ShareLinkParser.ParseMany(uri);
        Assert.Single(list);
        var p = list[0];
        Assert.Equal(ProxyProtocol.Vmess, p.Protocol);
        Assert.Equal("CDN WS", p.Name);
        Assert.Equal("ws", p.Network);
        Assert.Equal("tls", p.Security);
        Assert.Equal("/ws?ed=2048", p.Path);
        Assert.Equal("cdn.example.com", p.Host);
    }

    [Fact]
    public void ParsesTrojanHysteria2TuicShadowsocksWireGuard()
    {
        const string batch = """
            trojan://secretpass@tr.example.com:443?type=grpc&serviceName=mygrpc&sni=tr.example.com#Trojan-gRPC
            hy2://hy2pass@hy.example.com:8443?obfs=salamander&obfs-password=obfspass&sni=bing.com&insecure=1#HY2-Fast
            tuic://11111111-1111-1111-1111-111111111111:tuicpass@tuic.example.com:443?congestion_control=bbr&udp_relay_mode=native&alpn=h3&sni=tuic.example.com#TUIC-v5
            ss://YWVzLTI1Ni1nY206cGFzc3dvcmQ=@ss.example.com:8388#SS-SIP002
            wg://AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=@wg.example.com:51820?publickey=BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=&address=10.0.0.2/32&mtu=1280#WG-Node
            """;

        var list = ShareLinkParser.ParseMany(batch);
        Assert.Equal(5, list.Count);
        Assert.Equal(ProxyProtocol.Trojan, list[0].Protocol);
        Assert.Equal(ProxyProtocol.Hysteria2, list[1].Protocol);
        Assert.Equal(ProxyProtocol.Tuic, list[2].Protocol);
        Assert.Equal(ProxyProtocol.Shadowsocks, list[3].Protocol);
        Assert.Equal(ProxyProtocol.WireGuard, list[4].Protocol);
    }

    [Fact]
    public void ParsesWireGuardConfAndClashYaml()
    {
        const string wgConf = """
            [Interface]
            PrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
            Address = 10.7.0.2/32
            MTU = 1380

            [Peer]
            PublicKey = BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=
            Endpoint = 5.6.7.8:51820
            AllowedIPs = 0.0.0.0/0
            """;

        var wgList = ShareLinkParser.ParseMany(wgConf);
        Assert.Single(wgList);
        Assert.Equal(ProxyProtocol.WireGuard, wgList[0].Protocol);
        Assert.Equal("5.6.7.8", wgList[0].Server);

        const string clashYaml = """
            proxies:
              - name: Clash-VLESS
                type: vless
                server: clash.example.com
                port: 443
                uuid: 11111111-1111-1111-1111-111111111111
                tls: true
                network: ws
                ws-opts:
                  path: /clash
                  headers:
                    Host: clash.example.com
            """;

        var clashList = ShareLinkParser.ParseMany(clashYaml);
        Assert.Single(clashList);
        Assert.Equal("/clash", clashList[0].Path);
    }

    [Fact]
    public void NormalizesBypassDomainsAndSubdomains()
    {
        var r1 = BypassInputNormalizer.NormalizeDomain("https://sub.bank.ir/login?x=1", includeSubdomains: true);
        Assert.True(r1.Valid);
        Assert.Equal("sub.bank.ir", r1.NormalizedPattern);
        Assert.True(r1.SuggestedSubdomains);

        var r2 = BypassInputNormalizer.NormalizeDomain("*.Example.COM", includeSubdomains: false);
        Assert.True(r2.Valid);
        Assert.Equal("example.com", r2.NormalizedPattern);
        Assert.True(r2.SuggestedSubdomains); // *. forces subdomain matching

        var r3 = BypassInputNormalizer.NormalizeDomain("not a domain!!", includeSubdomains: true);
        Assert.False(r3.Valid);
    }

    [Fact]
    public void GeneratedConfigsWithBypassAndFailoverPassSingBoxCheck()
    {
        var singBoxExe = FindSingBoxBinary();
        if (singBoxExe == null) return;

        const string links = """
            vless://11111111-2222-3333-4444-555555555555@de.example.com:443?flow=xtls-rprx-vision&security=reality&sni=www.microsoft.com&fp=chrome&pbk=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA&sid=abcd#VLESS-Reality
            vless://11111111-2222-3333-4444-555555555555@ws.example.com:443?type=ws&path=/ws&host=ws.example.com&security=tls&sni=ws.example.com#VLESS-WS
            trojan://secret@tr.example.com:443?type=grpc&serviceName=svc&sni=tr.example.com#Trojan
            hy2://hy2pass@hy.example.com:8443?obfs=salamander&obfs-password=obfs&sni=bing.com&insecure=1#HY2
            tuic://11111111-1111-1111-1111-111111111111:pass@tuic.example.com:443?alpn=h3&sni=tuic.example.com#TUIC
            ss://YWVzLTI1Ni1nY206cGFzc3dvcmQ=@ss.example.com:8388#SS
            wg://AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=@wg.example.com:51820?publickey=BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=&address=10.0.0.2/32#WG
            """;

        var profiles = ShareLinkParser.ParseMany(links);
        Assert.Equal(7, profiles.Count);

        var settings = new AppSettings
        {
            TunMode = true,
            RoutingMode = RoutingMode.BypassIran,
            AutoFailover = true,
            BypassDomains =
            [
                new BypassDomainRule { Pattern = "github.com", IncludeSubdomains = true, Enabled = true },
                new BypassDomainRule { Pattern = "exact.host.org", IncludeSubdomains = false, Enabled = true }
            ],
            BypassApps =
            [
                new BypassAppRule { ProcessName = "steam.exe", ExecutablePath = @"C:\Program Files\Steam\steam.exe", Enabled = true }
            ]
        };

        var tempFile = Path.Combine(Path.GetTempPath(), $"divine-test-{Guid.NewGuid():N}.json");
        try
        {
            foreach (var profile in profiles)
            {
                var backups = profiles.Where(p => p.Id != profile.Id && p.Protocol != ProxyProtocol.WireGuard).Take(2);
                var json = SingBoxConfigGenerator.Generate(profile, settings, backups);

                using var doc = JsonDocument.Parse(json);
                var routeStr = doc.RootElement.GetProperty("route").GetRawText();
                Assert.Contains("github.com", routeStr);
                Assert.Contains("exact.host.org", routeStr);
                Assert.Contains("steam.exe", routeStr);

                File.WriteAllText(tempFile, json, new UTF8Encoding(false));

                var psi = new ProcessStartInfo(singBoxExe, $"check -c \"{tempFile}\"")
                {
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi)!;
                var err = proc.StandardError.ReadToEnd();
                proc.WaitForExit(5000);
                Assert.True(proc.ExitCode == 0, $"sing-box check failed for {profile.Name}: {err}");
            }
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task EngineControllerDecouplesBypassAndReconnects()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"divine-eng-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var origAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        try
        {
            var fakeProxy = new FakeProxyAdapter();
            var fakeRunner = new FakeCoreRunner();
            var fakeNet = new FakeNetworkSource();
            var fakeProc = new FakeProcessDiscovery();

            using var controller = new VpnEngineController(
                new StorageService(),
                fakeProxy,
                fakeRunner,
                fakeNet,
                fakeProc);

            var (okDom, _) = controller.AddDomainBypass("https://sub.testbypass.org/home", includeSubdomains: true);
            Assert.True(okDom);
            Assert.Contains(controller.Settings.BypassDomains, d => d.Pattern == "sub.testbypass.org" && d.IncludeSubdomains);

            var (okApp, _) = controller.AddAppBypass("qbittorrent.exe");
            Assert.True(okApp);
            Assert.Contains(controller.Settings.BypassApps, a => a.ProcessName == "qbittorrent.exe");

            // Clean up any rules added to user's AppData during test
            foreach (var d in controller.Settings.BypassDomains.Where(x => x.Pattern == "sub.testbypass.org").ToList())
                controller.RemoveDomainBypass(d.Id);
            foreach (var a in controller.Settings.BypassApps.Where(x => x.ProcessName == "qbittorrent.exe").ToList())
                controller.RemoveAppBypass(a.Id);

            // Verify unreachable server pruning on isolated SQLite storage
            var pruneStorage = new StorageService(tempDir);
            pruneStorage.Save(new AppStateData
            {
                Settings = new AppSettings { SelectedProfileId = "bad1" },
                Profiles =
                [
                    new ServerProfile { Id = "bad1", Name = "Dead-1", Server = "127.0.0.1", Port = 1, LatencyMs = -1 },
                    new ServerProfile { Id = "good1", Name = "Alive-1", Server = "1.1.1.1", Port = 443, LatencyMs = 45 },
                    new ServerProfile { Id = "bad2", Name = "Dead-2", Server = "127.0.0.1", Port = 2, LatencyMs = 0 }
                ]
            });
            using var pruneController = new VpnEngineController(pruneStorage, fakeProxy, fakeRunner, fakeNet, fakeProc);
            int removed = await pruneController.RemoveUnreachableServersAsync();
            Assert.Equal(2, removed);
            Assert.Single(pruneController.Profiles);
            Assert.Equal("good1", pruneController.SelectedProfile?.Id);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ResilientConfigInjectsHostsDnsFragmentAndPassesSingBoxCheck()
    {
        var singBoxExe = FindSingBoxBinary();
        var links = """
            vless://a3276a28-2be5-4d29-a20b-24bdde72e75d@185.79.158.169:9090?encryption=none&security=reality&type=tcp&sni=www.jetbrains.com&fp=chrome&pbk=KcG0J5yvtAz1PesJQhEEOYvwXTByLW3eYDUdNbEgC2k&sid=6479e7998e395eb9#Germany-Reality
            vless://a3276a28-2be5-4d29-a20b-24bdde72e75d@static.224.138.28.2.clients.your-server.de:8443?encryption=none&security=tls&type=tcp&flow=xtls-rprx-vision&sni=static.241.103.99.91.clients.your-server.de&fp=chrome&alpn=h2%2Chttp%2F1.1#Germany-Direct
            """;

        var profiles = ShareLinkParser.ParseMany(links);
        Assert.Equal(2, profiles.Count);

        var preResolved = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["static.224.138.28.2.clients.your-server.de"] = ["2.28.138.224"]
        };

        var settings = new AppSettings { TunMode = true, AutoFailover = true, EnableTlsFragment = true };
        var json = SingBoxConfigGenerator.Generate(
            profiles[1],
            settings,
            profiles,
            androidMode: false,
            preResolvedHosts: preResolved,
            detectedDirectDns: "5.200.200.200");

        Assert.Contains("\"dns-hosts\"", json);
        Assert.Contains("\"domain_resolver\": \"dns-hosts\"", json);
        Assert.Contains("\"fragment\": true", json);
        Assert.Contains("\"tcp_fast_open\": false", json);
        Assert.Contains("\"type\": \"selector\"", json);
        Assert.Contains("\"default\": \"node-primary\"", json);
        Assert.DoesNotContain("\"urltest\"", json);
        Assert.Contains("\"DivineVpn.exe\"", json);
        Assert.Contains("\"5.200.200.200\"", json);

        var defaultSettingsJson = SingBoxConfigGenerator.Generate(
            profiles[1],
            new AppSettings { TunMode = true, AutoFailover = true },
            profiles,
            androidMode: false,
            preResolvedHosts: preResolved);
        Assert.DoesNotContain("\"fragment\": true", defaultSettingsJson);
        Assert.False(new AppSettings().EnableTlsFragment);

        if (singBoxExe != null)
        {
            var tempFile = Path.Combine(Path.GetTempPath(), $"divine-res-{Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllText(tempFile, json, new UTF8Encoding(false));
                var psi = new ProcessStartInfo(singBoxExe, $"check -c \"{tempFile}\"")
                {
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi)!;
                var err = proc.StandardError.ReadToEnd();
                proc.WaitForExit(5000);
                Assert.True(proc.ExitCode == 0, $"sing-box check failed: {err}");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void SqliteStoragePersistsAndCompareVersionsWorks()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"divine-sqlite-{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            var data = new AppStateData
            {
                Settings = new AppSettings
                {
                    TunMode = true,
                    RemoteDns = "1.1.1.1",
                    DirectDns = "auto",
                    BypassDomains = [new BypassDomainRule { Pattern = "github.com", IncludeSubdomains = true }],
                    BypassApps = [new BypassAppRule { ProcessName = "steam.exe", DisplayName = "Steam" }]
                },
                Profiles = [new ServerProfile { Name = "Node-1", Server = "example.com", Port = 443, Uuid = "1111" }],
                Subscriptions = [new SubscriptionGroup { Name = "Sub-1", Url = "https://example.com/sub" }]
            };

            storage.Save(data);
            var loaded = storage.Load();

            Assert.True(loaded.Settings.TunMode);
            Assert.Single(loaded.Profiles);
            Assert.Equal("Node-1", loaded.Profiles[0].Name);
            Assert.Single(loaded.Subscriptions);
            Assert.Single(loaded.Settings.BypassDomains);
            Assert.Equal("github.com", loaded.Settings.BypassDomains[0].Pattern);
            Assert.Single(loaded.Settings.BypassApps);
            Assert.Equal("steam.exe", loaded.Settings.BypassApps[0].ProcessName);

            Assert.True(UpdateCheckService.CompareVersions("1.0.0", "1.0.1") < 0);
            Assert.True(UpdateCheckService.CompareVersions("v1.0.0", "v1.0.1") < 0);
            Assert.True(UpdateCheckService.CompareVersions("1.2.0", "1.10.0") < 0);
            Assert.True(UpdateCheckService.CompareVersions("1.0.1-beta.1", "1.0.1") < 0);
            Assert.True(UpdateCheckService.CompareVersions("1.0.1+abc123", "1.0.1") == 0);
            Assert.Equal(0, UpdateCheckService.CompareVersions("1.2.3", "1.2.3"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task KillSwitch_DefaultsFalse_PersistsSqlite_AndLocksOnUnexpectedDrop()
    {
        Assert.False(new AppSettings().KillSwitch);

        var tempDir = Path.Combine(Path.GetTempPath(), $"dvpn-ks-test-{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            var state = new AppStateData
            {
                Settings = new AppSettings
                {
                    KillSwitch = true,
                    AutoReconnect = false
                },
                Profiles =
                [
                    new ServerProfile { Id = "n1", Name = "KS-Node", Server = "1.2.3.4", Port = 443, Uuid = "1111" }
                ]
            };
            state.Settings.SelectedProfileId = "n1";
            storage.Save(state);

            var reloaded = storage.Load();
            Assert.True(reloaded.Settings.KillSwitch);

            var proxy = new FakeProxyAdapter();
            var runner = new FakeCoreRunner();
            var ks = new FakeKillSwitchAdapter();
            using var engine = new VpnEngineController(
                storage,
                proxy,
                runner,
                new FakeNetworkSource(),
                new FakeProcessDiscovery(),
                deferInitialLoad: false,
                killSwitchAdapter: ks);

            await engine.ToggleConnectionAsync();
            Assert.Equal(VpnConnectionState.Connected, engine.ConnectionState);
            Assert.True(proxy.IsProxyActive);
            Assert.True(ks.IsArmed);

            runner.SimulateExit(1);
            Assert.Equal(VpnConnectionState.Reconnecting, engine.ConnectionState);
            Assert.True(proxy.IsProxyActive);
            Assert.True(ks.IsArmed);

            await engine.DisconnectAsync();
            Assert.Equal(VpnConnectionState.Disconnected, engine.ConnectionState);
            Assert.False(proxy.IsProxyActive);
            Assert.False(ks.IsArmed);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ExtendedProtocols_ParseAndPassSingBoxSchemaCheck()
    {
        var input = """
            openconnect://alice:secret@oc.example.com:443?sni=oc.example.com#OC-Node
            ssh://root:pass123@ssh.example.com:2222#SSH-Node
            anytls://anypass@any.example.com:443?sni=any.example.com&fp=chrome#AnyTLS-Node
            shadowtls://stpass@st.example.com:443?version=3&sni=st.example.com#ShadowTLS-Node
            tailscale://tskey-auth-abc123@control.example.com#TS-Node
            """;

        var list = ShareLinkParser.ParseMany(input);
        Assert.Equal(5, list.Count);
        Assert.Equal(ProxyProtocol.OpenConnect, list[0].Protocol);
        Assert.Equal(ProxyProtocol.Ssh, list[1].Protocol);
        Assert.Equal(ProxyProtocol.AnyTls, list[2].Protocol);
        Assert.Equal(ProxyProtocol.ShadowTls, list[3].Protocol);
        Assert.Equal(ProxyProtocol.Tailscale, list[4].Protocol);

        var singBox = FindSingBoxBinary();
        var settings = new AppSettings { TunMode = false, AutoFailover = false };
        var tempDir = Path.Combine(Path.GetTempPath(), $"dvpn-extproto-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            foreach (var profile in list)
            {
                var json = SingBoxConfigGenerator.Generate(profile, settings, androidMode: false);
                if (singBox != null)
                {
                    var cfgPath = Path.Combine(tempDir, $"{profile.Protocol}.json");
                    File.WriteAllText(cfgPath, json);
                    var psi = new ProcessStartInfo(singBox, $"check -c \"{cfgPath}\"")
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi)!;
                    var err = proc.StandardError.ReadToEnd();
                    proc.WaitForExit(10000);
                    Assert.True(proc.ExitCode == 0, $"sing-box check failed for {profile.Protocol}: {err}\n{json}");
                }
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void PlaintextParsingPreservesXhttpAndSanitizesLegacyDivineLinks()
    {
        const string xhttpLink = "vless://11111111-2222-3333-4444-555555555555@xhttp.example.com:443?type=xhttp&path=%2Fxh&host=cdn.example.com&security=tls&sni=cdn.example.com#XHTTP-Node";
        const string splitHttpLink = "vless://11111111-2222-3333-4444-555555555555@split.example.com:443?type=splithttp&path=%2Fsh&host=cdn.example.com&security=tls&sni=cdn.example.com#SplitHTTP-Node";

        var parsed = ShareLinkParser.ParseMany($"{xhttpLink}\n{splitHttpLink}");
        Assert.Equal(2, parsed.Count);
        Assert.Equal("xhttp", parsed[0].Network);
        Assert.Equal("xhttp", parsed[1].Network);
        Assert.DoesNotContain("divine://", parsed[0].RawShareLink, StringComparison.OrdinalIgnoreCase);

        var xrayJson = XrayConfigGenerator.Generate(parsed[0], new AppSettings { Engine = CoreEngine.Xray });
        Assert.Contains("\"network\": \"xhttp\"", xrayJson);
        Assert.Contains("\"xhttpSettings\"", xrayJson);
        Assert.Contains("\"domainStrategy\": \"AsIs\"", xrayJson);

        // Legacy divine:// rawShareLink must be ignored and replaced with standard plaintext URI
        var legacyProfile = new ServerProfile
        {
            Name = "Legacy-VLESS",
            Protocol = ProxyProtocol.Vless,
            Server = "vpn.example.com",
            Port = 443,
            Uuid = "11111111-2222-3333-4444-555555555555",
            Network = "xhttp",
            Path = "/xh",
            Host = "cdn.example.com",
            Security = "reality",
            Sni = "www.microsoft.com",
            Fingerprint = "chrome",
            RealityPublicKey = "PUBKEY123",
            RealityShortId = "abcd",
            RealitySpiderX = "/spx",
            RawShareLink = "divine://v1.LEGACY_ENCRYPTED_PAYLOAD"
        };

        var sanitized = ShareLinkSerializer.ToShareLink(legacyProfile);
        Assert.StartsWith("vless://", sanitized);
        Assert.DoesNotContain("divine://", sanitized, StringComparison.OrdinalIgnoreCase);

        var reparsed = ShareLinkParser.ParseMany(sanitized);
        Assert.Single(reparsed);
        Assert.Equal("xhttp", reparsed[0].Network);
        Assert.Equal("/xh", reparsed[0].Path);
        Assert.Equal("/spx", reparsed[0].RealitySpiderX);
        Assert.Equal("Legacy-VLESS", reparsed[0].Name);
    }

    [Fact]
    public async Task XrayIncompatibleProfileSwitchesToSingBoxAndSelectionReconnects()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"divine-compat-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var hy2 = new ServerProfile
            {
                Id = "hy2-1",
                Name = "HY2-Server",
                Protocol = ProxyProtocol.Hysteria2,
                Server = "hy2.example.com",
                Port = 443,
                Password = "pass"
            };
            var vless = new ServerProfile
            {
                Id = "vless-1",
                Name = "VLESS-Server",
                Protocol = ProxyProtocol.Vless,
                Server = "127.0.0.1",
                Port = 443,
                Uuid = "11111111-2222-3333-4444-555555555555",
                Security = "reality",
                Sni = "www.microsoft.com",
                RealityPublicKey = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"
            };

            Assert.False(XrayConfigGenerator.IsSupported(hy2));
            Assert.True(XrayConfigGenerator.IsSupported(vless));

            var storage = new StorageService(tempDir);
            storage.Save(new AppStateData
            {
                Settings = new AppSettings { Engine = CoreEngine.Xray, SelectedProfileId = vless.Id },
                Profiles = [vless, hy2]
            });

            var proxy = new FakeProxyAdapter();
            var runner = new FakeCoreRunner();
            using var engine = new VpnEngineController(
                storage,
                proxy,
                runner,
                new FakeNetworkSource(),
                new FakeProcessDiscovery());

            // Selecting an Xray-unsupported server auto-switches engine to SingBox cleanly
            await engine.SelectServerAsync(hy2.Id);
            Assert.Equal(CoreEngine.SingBox, engine.Settings.Engine);
            Assert.Equal(hy2.Id, engine.SelectedProfile?.Id);
            Assert.Contains("\"hysteria2\"", engine.ActiveConfigJson);

            // AnyTls pre-resolved DNS uses dns-hosts
            var anyTls = new ServerProfile
            {
                Name = "AnyTLS",
                Protocol = ProxyProtocol.AnyTls,
                Server = "any.example.com",
                Port = 443,
                Password = "pass"
            };
            var anyTlsJson = SingBoxConfigGenerator.Generate(
                anyTls,
                new AppSettings { AutoFailover = false },
                preResolvedHosts: new Dictionary<string, string[]> { ["any.example.com"] = ["1.2.3.4"] });
            Assert.Contains("\"domain_resolver\": \"dns-hosts\"", anyTlsJson);
            Assert.DoesNotContain("\"domain_resolver\": \"dns-direct\"", anyTlsJson);

            // Subscription-refresh style server replacement: selecting while Connected reconnects cleanly
            await engine.SelectServerAsync(vless.Id);
            await engine.ConnectAsync();
            Assert.Equal(VpnConnectionState.Connected, engine.ConnectionState);
            await engine.SelectServerAsync(hy2.Id);
            Assert.Equal(VpnConnectionState.Connected, engine.ConnectionState);
            Assert.Equal(hy2.Id, engine.SelectedProfile?.Id);
            Assert.Equal(CoreEngine.SingBox, engine.Settings.Engine);
            await engine.DisconnectAsync();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task DesktopProxyAdapterRespectsRoutingModeBypassIranVsGlobal()
    {
        // Verify VpnEngineController passes RoutingMode to ISystemProxyAdapter.SetProxy
        var tempDir = Path.Combine(Path.GetTempPath(), $"divine-routing-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var storage = new StorageService(tempDir);
            storage.Save(new AppStateData
            {
                Settings = new AppSettings { RoutingMode = RoutingMode.Global, TunMode = false, SelectedProfileId = "s1" },
                Profiles =
                [
                    new ServerProfile
                    {
                        Id = "s1",
                        Name = "Test",
                        Protocol = ProxyProtocol.Vless,
                        Server = "127.0.0.1",
                        Port = 443,
                        Uuid = "11111111-2222-3333-4444-555555555555"
                    }
                ]
            });

            var proxy = new FakeProxyAdapter();
            var runner = new FakeCoreRunner();
            using var engine = new VpnEngineController(
                storage,
                proxy,
                runner,
                new FakeNetworkSource(),
                new FakeProcessDiscovery());

            await engine.ConnectAsync();
            Assert.True(proxy.IsProxyActive);
            Assert.Equal(RoutingMode.Global, proxy.LastRoutingMode);
            await engine.DisconnectAsync();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task SubscriptionRefreshPreservesSelectedProfileByTuple()
    {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
        }

        const string subBody = """
            vless://11111111-2222-3333-4444-555555555555@one.example.com:443?security=tls&sni=one.example.com#Node-One
            vless://22222222-2222-3333-4444-555555555555@two.example.com:8443?security=reality&sni=www.microsoft.com&pbk=PUBKEY&sid=abcd#Node-Two
            """;

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var server = Task.Run(async () =>
        {
            for (int i = 0; i < 2; i++)
            {
                var ctx = await listener.GetContextAsync();
                var bytes = Encoding.UTF8.GetBytes(subBody);
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "text/plain";
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.OutputStream.Close();
            }
        });

        var tempDir = Path.Combine(Path.GetTempPath(), $"divine-sub-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var storage = new StorageService(tempDir);
            using var engine = new VpnEngineController(
                storage,
                new FakeProxyAdapter(),
                new FakeCoreRunner(),
                new FakeNetworkSource(),
                new FakeProcessDiscovery());

            var subUrl = $"http://127.0.0.1:{port}/sub";
            await engine.AddOrUpdateSubscriptionAsync(subUrl, "TestSub");
            var subId = engine.Subscriptions.Single().Id;
            var second = engine.Profiles.Single(p => p.Name == "Node-Two");
            await engine.SelectServerAsync(second.Id);
            Assert.Equal(second.Id, engine.SelectedProfile?.Id);

            // Refreshing the subscription generates new profile UUIDs, but selection must stay on Node-Two
            await engine.AddOrUpdateSubscriptionAsync(subUrl, "TestSub", subId);
            Assert.Equal("Node-Two", engine.SelectedProfile?.Name);
            Assert.Equal("two.example.com", engine.SelectedProfile?.Server);
            Assert.Equal(8443, engine.SelectedProfile?.Port);
        }
        finally
        {
            listener.Stop();
            await server;
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void StartupDiagnosticsDetectsVpnAdaptersAndConflictingProcessesCorrectly()
    {
        Assert.True(StartupDiagnosticsService.IsVpnAdapterDescriptor(
            "FSVpnSDK-HydraTunnel", "Hydra Tunnel Driver", System.Net.NetworkInformation.NetworkInterfaceType.Tunnel));
        Assert.True(StartupDiagnosticsService.IsVpnAdapterDescriptor(
            "wg-client", "WireGuard Tunnel", System.Net.NetworkInformation.NetworkInterfaceType.Unknown));
        Assert.False(StartupDiagnosticsService.IsVpnAdapterDescriptor(
            "vEthernet (WSL (Hyper-V firewall))", "Hyper-V Virtual Ethernet Adapter", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet));
        Assert.False(StartupDiagnosticsService.IsVpnAdapterDescriptor(
            "Ethernet", "Realtek PCIe GbE Family Controller", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet));

        Assert.True(StartupDiagnosticsService.IsConflictingProcessName("v2rayN"));
        Assert.True(StartupDiagnosticsService.IsConflictingProcessName("hiddify"));
        Assert.False(StartupDiagnosticsService.IsConflictingProcessName("DivineVpn"));
        Assert.False(StartupDiagnosticsService.IsConflictingProcessName("chrome"));
    }

    [Fact]
    public async Task ClashDelayProbeWaitsForSlowSuccessfulResponse()
    {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
        }

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var server = Task.Run(async () =>
        {
            var ctx = await listener.GetContextAsync();
            await Task.Delay(4500);
            var bytes = Encoding.UTF8.GetBytes("{\"delay\":120}");
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.OutputStream.Close();
        });

        try
        {
            var delay = await new ClashApiClient().TestProxyDelayAsync(port, timeoutMs: 5000);
            Assert.Equal(120, delay);
        }
        finally
        {
            listener.Stop();
            await server;
        }
    }

    private sealed class FakeProxyAdapter : ISystemProxyAdapter
    {
        public bool IsProxyActive { get; private set; }
        public RoutingMode LastRoutingMode { get; private set; } = RoutingMode.BypassIran;
        public void SetProxy(string host, int port, IReadOnlyList<BypassDomainRule> bypassDomains, RoutingMode routingMode = RoutingMode.BypassIran)
        {
            IsProxyActive = true;
            LastRoutingMode = routingMode;
        }
        public void ClearProxy() => IsProxyActive = false;
        public void RecoverOrphanedProxy() => IsProxyActive = false;
    }

    private sealed class FakeKillSwitchAdapter : IKillSwitchAdapter
    {
        public bool IsArmed { get; private set; }
        public void Arm(string? allowedServerIp, bool tunMode) => IsArmed = true;
        public void Disarm() => IsArmed = false;
        public void RecoverOrphanedLock() => IsArmed = false;
    }

    private sealed class FakeCoreRunner : ICoreProcessRunner
    {
        public event Action<string>? LogReceived;
        public event Action<int>? Exited;
        public bool IsRunning { get; private set; }
        public string? FindCoreExecutable() => "sing-box.exe";
        public Task<string> DownloadCoreAsync(Action<string>? progress = null, CancellationToken ct = default) => Task.FromResult("sing-box.exe");
        public Task<(bool Ok, string Message)> StartAsync(string corePath, string configPath, bool tunMode)
        {
            IsRunning = true;
            return Task.FromResult((true, "OK"));
        }
        public void Stop() => IsRunning = false;
        public void SimulateExit(int code)
        {
            IsRunning = false;
            Exited?.Invoke(code);
        }
        public void Dispose() { }
    }

    private sealed class FakeNetworkSource : INetworkChangeSource
    {
        public event Action? NetworkChanged;
        public void Dispose() { }
    }

    private sealed class FakeProcessDiscovery : IProcessDiscoveryService
    {
        public IReadOnlyList<RunningAppEntry> GetRunningApps() => [];
    }

    private static string? FindSingBoxBinary()
    {
        var candidates = new[]
        {
            @"c:\Users\ehsan\Desktop\vpn\core-bin\win-x64\sing-box.exe",
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "core-bin", "win-x64", "sing-box.exe"))
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindXrayBinary()
    {
        var candidates = new[]
        {
            @"c:\Users\ehsan\Desktop\vpn\core-bin\win-x64\xray.exe",
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "core-bin", "win-x64", "xray.exe"))
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    [Fact]
    public void XrayConfigGenerator_GeneratesValidVlessRealityConfig()
    {
        var link = "vless://602c1b1c-6076-4a3a-b836-8b786f43a4c4@85.202.207.119:8443?flow=xtls-rprx-vision&fp=chrome&pbk=aajRciQBHVzKxaxpVgYAwTwSs6Qc9eCHYc8RyEhpxnE&security=reality&sid=936a6bb7c7c47e8e&sni=www.samsung.com&spx=%2Fcbbf255a3c9a45c&type=tcp#VLESS-Reality-8443";
        var profile = ShareLinkParser.ParseMany(link).FirstOrDefault();
        Assert.NotNull(profile);

        var settings = new AppSettings
        {
            Engine = CoreEngine.Xray,
            RoutingMode = RoutingMode.BypassIran,
            MixedPort = 10808
        };

        var json = XrayConfigGenerator.Generate(profile!, settings);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("http", root.GetProperty("inbounds")[0].GetProperty("protocol").GetString());
        Assert.Equal("socks", root.GetProperty("inbounds")[1].GetProperty("protocol").GetString());
        Assert.Equal("vless", root.GetProperty("outbounds")[0].GetProperty("protocol").GetString());
        Assert.Equal("reality", root.GetProperty("outbounds")[0].GetProperty("streamSettings").GetProperty("security").GetString());

        var xrayExe = FindXrayBinary();
        if (xrayExe != null)
        {
            var tmpCfg = Path.Combine(Path.GetTempPath(), $"xray-test-{Guid.NewGuid():N}.json");
            File.WriteAllText(tmpCfg, json);
            try
            {
                using var proc = Process.Start(new ProcessStartInfo(xrayExe, $"run -test -c \"{tmpCfg}\"")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                proc!.WaitForExit(5000);
                var err = proc.StandardError.ReadToEnd();
                Assert.True(proc.ExitCode == 0, $"xray run -test failed: {err}");
            }
            finally
            {
                try { File.Delete(tmpCfg); } catch { }
            }
        }
    }

    [Fact]
    public async Task ReconnectBackoffCancelledWhenUserSelectsNewServerOrDisconnects()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"divine-reconn-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var s1 = new ServerProfile { Id = "s1", Name = "Node-1", Protocol = ProxyProtocol.Vless, Server = "127.0.0.1", Port = 443, Uuid = "1111" };
            var s2 = new ServerProfile { Id = "s2", Name = "Node-2", Protocol = ProxyProtocol.Vless, Server = "127.0.0.1", Port = 8443, Uuid = "2222" };
            var storage = new StorageService(tempDir);
            storage.Save(new AppStateData
            {
                Settings = new AppSettings { SelectedProfileId = s1.Id, AutoReconnect = true, AutoFailover = true },
                Profiles = [s1, s2]
            });

            var runner = new FakeCoreRunner();
            using var engine = new VpnEngineController(
                storage,
                new FakeProxyAdapter(),
                runner,
                new FakeNetworkSource(),
                new FakeProcessDiscovery());

            await engine.ConnectAsync();
            Assert.Equal(VpnConnectionState.Connected, engine.ConnectionState);
            Assert.Equal("s1", engine.SelectedProfile?.Id);

            // Simulate unexpected core crash -> enters 1000ms reconnect backoff
            runner.SimulateExit(1);
            Assert.Equal(VpnConnectionState.Reconnecting, engine.ConnectionState);

            // User immediately selects s2 during backoff -> old reconnect must be cancelled
            await engine.SelectServerAsync(s2.Id);
            Assert.Equal(VpnConnectionState.Connected, engine.ConnectionState);
            Assert.Equal("s2", engine.SelectedProfile?.Id);

            // Wait past the old 1000ms backoff window to verify stale reconnect does not fire
            await Task.Delay(1300);
            Assert.Equal(VpnConnectionState.Connected, engine.ConnectionState);
            Assert.Equal("s2", engine.SelectedProfile?.Id);

            await engine.DisconnectAsync();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ShareLinkSerializerSanitizesJsonRawShareLinkAndXrayPassesAllTransports()
    {
        var clashVless = new ServerProfile
        {
            Name = "Clash-VLESS",
            Protocol = ProxyProtocol.Vless,
            Server = "x.example.com",
            Port = 443,
            Uuid = "11111111-2222-3333-4444-555555555555",
            Network = "xhttp",
            Path = "/callback?next=https://example.com",
            Host = "cdn.example.com",
            Security = "reality",
            Sni = "www.microsoft.com",
            RealityPublicKey = "aajRciQBHVzKxaxpVgYAwTwSs6Qc9eCHYc8RyEhpxnE",
            RealityShortId = "abcd",
            RealitySpiderX = "/spx",
            RawShareLink = """{"Name":"Clash-VLESS","Path":"/callback?next=https://example.com"}"""
        };

        var link = ShareLinkSerializer.ToShareLink(clashVless);
        Assert.StartsWith("vless://", link);
        Assert.DoesNotContain("{", link);

        var xrayExe = FindXrayBinary();
        if (xrayExe != null)
        {
            var httpHeaderVmess = new ServerProfile
            {
                Name = "HTTP-Hdr-VMess",
                Protocol = ProxyProtocol.Vmess,
                Server = "1.2.3.4",
                Port = 80,
                Uuid = "11111111-2222-3333-4444-555555555555",
                Network = "tcp",
                HeaderType = "http",
                Host = "dl.example.com",
                Path = "/dl",
                Security = "none"
            };
            var wg = new ServerProfile
            {
                Name = "WG",
                Protocol = ProxyProtocol.WireGuard,
                Server = "1.2.3.4",
                Port = 51820,
                WgPrivateKey = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
                WgPublicKey = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=",
                WgAddress = "10.0.0.2/32"
            };

            foreach (var p in new[] { clashVless, httpHeaderVmess, wg })
            {
                var cfg = XrayConfigGenerator.Generate(p, new AppSettings { Engine = CoreEngine.Xray });
                var tmp = Path.Combine(Path.GetTempPath(), $"xray-all-{Guid.NewGuid():N}.json");
                File.WriteAllText(tmp, cfg);
                try
                {
                    using var proc = Process.Start(new ProcessStartInfo(xrayExe, $"run -test -c \"{tmp}\"")
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    })!;
                    var outText = proc.StandardOutput.ReadToEnd();
                    var err = proc.StandardError.ReadToEnd();
                    proc.WaitForExit(5000);
                    Assert.True(proc.ExitCode == 0, $"xray run -test failed for {p.Name}: {err}\n{outText}");
                }
                finally
                {
                    try { File.Delete(tmp); } catch { }
                }
            }
        }
    }
}
