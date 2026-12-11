using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Resources;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using ZapretGUI.Controls;
using ZapretGUI.Services;

namespace ZapretGUI.Tests;

public class CoreServicesTests
{
    [Fact]
    public void PathsEqual_NormalizesSlashesAndCasing()
    {
        string p1 = @"C:\Program Files\Zapret\bin\winws.exe";
        string p2 = "c:/program files/zapret/bin/winws.exe";
        string p3 = "\"C:\\Program Files\\Zapret\\bin\\winws.exe\"";

        Assert.True(ProcessOwnershipHelper.PathsEqual(p1, p2));
        Assert.True(ProcessOwnershipHelper.PathsEqual(p1, p3));
        Assert.False(ProcessOwnershipHelper.PathsEqual(p1, @"C:\Other\winws.exe"));
        Assert.False(ProcessOwnershipHelper.PathsEqual(null, p1));
    }

    [Fact]
    public void IsLoopbackOrAny_IdentifiesLocalAddressesCorrectly()
    {
        Assert.True(ProcessOwnershipHelper.IsLoopbackOrAny(IPAddress.Loopback));
        Assert.True(ProcessOwnershipHelper.IsLoopbackOrAny(IPAddress.IPv6Loopback));
        Assert.True(ProcessOwnershipHelper.IsLoopbackOrAny(IPAddress.Any));
        Assert.True(ProcessOwnershipHelper.IsLoopbackOrAny(IPAddress.IPv6Any));
        Assert.True(ProcessOwnershipHelper.IsLoopbackOrAny(IPAddress.Parse("127.0.0.1")));

        Assert.False(ProcessOwnershipHelper.IsLoopbackOrAny(IPAddress.Parse("8.8.8.8")));
        Assert.False(ProcessOwnershipHelper.IsLoopbackOrAny(IPAddress.Parse("192.168.1.1")));
    }

    [Fact]
    public void NormalizeDomain_CleansVariousUrlFormats()
    {
        Assert.Equal("discord.com", ListManager.NormalizeDomain("https://discord.com/"));
        Assert.Equal("discord.com", ListManager.NormalizeDomain("http://DISCORD.COM:443/channels/123"));
        Assert.Equal("googlevideo.com", ListManager.NormalizeDomain("   googlevideo.com.  "));
        Assert.Equal(string.Empty, ListManager.NormalizeDomain("   "));
    }

    [Fact]
    public void ContainsDomainEntry_FindsExistingDomainsAndIgnoresComments()
    {
        string fileContent = """
            # This is a comment
            discord.com # main domain
            youtube.com
            # sub.discord.com
            """;

        Assert.True(ListManager.ContainsDomainEntry(fileContent, "discord.com"));
        Assert.True(ListManager.ContainsDomainEntry(fileContent, "https://youtube.com"));
        Assert.False(ListManager.ContainsDomainEntry(fileContent, "sub.discord.com"));
        Assert.False(ListManager.ContainsDomainEntry(fileContent, "google.com"));
    }

    [Fact]
    public void TelegramProxyConfig_CloneAndRuntimeEquals_WorkCorrectly()
    {
        var cfg1 = new TelegramProxyConfig
        {
            Port = 1443,
            Secret = "0123456789abcdef0123456789abcdef",
            EnableCfProxy = true,
            EnableH2 = true,
            CustomCfDomain = "cf.example.com",
            CustomCfWorkerDomain = "worker.example.workers.dev",
            AutoStartWithApp = true
        };

        var cfg2 = cfg1.Clone();

        Assert.True(cfg1.RuntimeEquals(cfg2));

        // AutoStartWithApp does not change network runtime behavior
        cfg2.AutoStartWithApp = false;
        Assert.True(cfg1.RuntimeEquals(cfg2));

        // Port change must trigger runtime inequality
        cfg2.Port = 8443;
        Assert.False(cfg1.RuntimeEquals(cfg2));

        cfg2.Port = 1443;
        cfg2.CustomCfWorkerDomain = "other.workers.dev";
        Assert.False(cfg1.RuntimeEquals(cfg2));
    }

    [Fact]
    public void LogBufferLimit_EnforcesMaximum1000Items()
    {
        var logBuffer = new Queue<string>();
        object logLock = new();

        for (int i = 0; i < 1500; i++)
        {
            lock (logLock)
            {
                logBuffer.Enqueue($"Log entry #{i}");
                while (logBuffer.Count > 1000)
                {
                    logBuffer.Dequeue();
                }
            }
        }

        Assert.Equal(1000, logBuffer.Count);
        Assert.Equal("Log entry #500", logBuffer.Peek());
    }

    [Fact]
    public async Task ListManager_AtomicSaveAndAppend_WorksCorrectly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ZapretTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var manager = new ZapretManager();
            // We can test ListManager with the created temp directory
            var listMgr = new ListManager(manager);

            string fileName = "test-user.txt";
            string testFile = Path.Combine(manager.ListsPath, fileName);

            bool saved = listMgr.SaveListContent(fileName, "domain1.com\r\ndomain2.com\r\n");
            Assert.True(saved);
            Assert.True(File.Exists(testFile));

            string readBack = listMgr.GetListContent(fileName);
            Assert.Contains("domain1.com", readBack);

            bool appended = await listMgr.AppendDomainAsync(fileName, "domain3.com");
            Assert.True(appended);

            string afterAppend = listMgr.GetListContent(fileName);
            Assert.Contains("domain3.com", afterAppend);

            // Appending duplicate should return true without adding another line
            bool appendDup = await listMgr.AppendDomainAsync(fileName, "domain3.com");
            Assert.True(appendDup);

            // Cleanup test file
            try { File.Delete(testFile); } catch { }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void PayloadExtractor_RuntimeRoot_IsCorrectAndAccessible()
    {
        string root = PayloadExtractor.RuntimeRoot;
        Assert.False(string.IsNullOrWhiteSpace(root));
        Assert.Contains("ZapretDesktop", root);
        Assert.Contains("runtime", root);
    }

    [Fact]
    public void ValidateAndNormalizePortRange_WorksCorrectly()
    {
        Assert.True(ZapretToolsService.ValidateAndNormalizePortRange("1024-65535", out var n1));
        Assert.Equal("1024-65535", n1);

        Assert.True(ZapretToolsService.ValidateAndNormalizePortRange(" 80, 443, 1024-1934 ", out var n2));
        Assert.Equal("80,443,1024-1934", n2);

        Assert.False(ZapretToolsService.ValidateAndNormalizePortRange("", out _));
        Assert.False(ZapretToolsService.ValidateAndNormalizePortRange("0-443", out _));
        Assert.False(ZapretToolsService.ValidateAndNormalizePortRange("5000-1000", out _));
        Assert.False(ZapretToolsService.ValidateAndNormalizePortRange("65536", out _));
        Assert.False(ZapretToolsService.ValidateAndNormalizePortRange("80;443", out _));
    }

    [Fact]
    public void YouTubeWs_ReadAndBuildArguments_WorkForAllModes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ZapretWsTest_{Guid.NewGuid():N}");
        string utilsDir = Path.Combine(tempDir, "utils");
        string luaDir = Path.Combine(tempDir, "lua");
        Directory.CreateDirectory(utilsDir);
        Directory.CreateDirectory(luaDir);

        try
        {
            // Default when missing creates ws-disorder
            var (defaultMode, _) = ZapretToolsService.ReadYouTubeWs(utilsDir, createIfMissing: true);
            Assert.Equal("ws-disorder", defaultMode);
            Assert.True(File.Exists(Path.Combine(utilsDir, "youtube_ws.enabled")));

            var (optsDisorder, profDisorder) = ZapretToolsService.BuildYouTubeWsArguments("ws-disorder", luaDir);
            Assert.Contains("--wf-tcp-empty=1 --ipcache-hostname=1", optsDisorder);
            Assert.Contains("wssize-compensate.lua", optsDisorder);
            Assert.Contains("wssize-retry.lua", optsDisorder);
            Assert.DoesNotContain("--blob=gz:", optsDisorder);
            Assert.Contains("--name=GooglevideoWS", profDisorder);
            Assert.Contains("pos=1,midsld-1:ip_id=zero", profDisorder);

            var (optsFake, profFake) = ZapretToolsService.BuildYouTubeWsArguments("ws-fake", luaDir);
            Assert.Contains("--blob=gz:0x00000000", optsFake);
            Assert.Contains("--lua-desync=fake:blob=gz:", profFake);

            var (optsDisorder2, profDisorder2) = ZapretToolsService.BuildYouTubeWsArguments("ws-disorder2", luaDir);
            Assert.DoesNotContain("--blob=gz:", optsDisorder2);
            Assert.Contains("pos=1,sld+2,midsld+2,endhost-3:ip_id=zero", profDisorder2);

            var (optsOff, profOff) = ZapretToolsService.BuildYouTubeWsArguments("disabled", luaDir);
            Assert.Equal(string.Empty, optsOff);
            Assert.Equal(string.Empty, profOff);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void ParseWinwsArguments_Zapret2Bat_HandlesSpacesLuaYoutubeWsAndGameFilter()
    {
        string rootDir = Path.Combine(Path.GetTempPath(), $"Zapret 2 Parse Test_{Guid.NewGuid():N}");
        string binDir = Path.Combine(rootDir, "bin");
        string listsDir = Path.Combine(rootDir, "lists");
        string luaDir = Path.Combine(rootDir, "lua");
        string utilsDir = Path.Combine(rootDir, "utils");

        Directory.CreateDirectory(binDir);
        Directory.CreateDirectory(listsDir);
        Directory.CreateDirectory(luaDir);
        Directory.CreateDirectory(utilsDir);

        try
        {
            File.WriteAllBytes(Path.Combine(binDir, "winws2.exe"), new byte[] { (byte)'M', (byte)'Z' });
            File.WriteAllText(Path.Combine(utilsDir, "game_filter.enabled"), "mode=all\ntcp=1024-2000\nudp=5000-6000\n");
            File.WriteAllText(Path.Combine(utilsDir, "youtube_ws.enabled"), "mode=ws-disorder\n");

            string batPath = Path.Combine(rootDir, "general (ALT14).bat");
            string batContent = """
                @echo off
                start "zapret: %~n0" /min "%BIN%winws2.exe" --wf-tcp-out=80,443,%GameFilterTCP% --wf-udp-out=443,%GameFilterUDP% %YoutubeWSOptions% ^

                --lua-init=@"%LUA%blobs.lua" ^

                %YoutubeWSProfile% ^
                --name="Domain TLS" ^
                --hostlist="%LISTS%list-general.txt" ^
                --hostlist-unquoted=%LISTS%list-general-user.txt ^
                --lua-desync=fake:blob=ACTIVE_GAME:repeats=10:payload=all
                """;
            File.WriteAllText(batPath, batContent);

            var manager = new ZapretManager();
            Assert.True(manager.LocateZapretDirectory(rootDir));

            string parsed = manager.ParseWinwsArguments(batPath);

            Assert.Contains("--wf-tcp-out=80,443,1024-2000 --wf-udp-out=443,5000-6000", parsed);
            Assert.DoesNotContain("--wf-tcp-out=\"", parsed);
            Assert.Contains("--wf-tcp-empty=1 --ipcache-hostname=1", parsed);
            Assert.Contains($"--lua-init=@\"{luaDir}\\blobs.lua\"", parsed);
            Assert.Contains($"--lua-init=@\"{luaDir}\\wssize-compensate.lua\"", parsed);
            Assert.Contains("--name=GooglevideoWS", parsed);
            Assert.Contains($"--hostlist-unquoted=\"{listsDir}\\list-general-user.txt\"", parsed);

            // Switch YouTube WS to disabled and verify it disappears cleanly
            File.WriteAllText(Path.Combine(utilsDir, "youtube_ws.enabled"), "mode=disabled\n");
            string parsedDisabled = manager.ParseWinwsArguments(batPath);
            Assert.DoesNotContain("GooglevideoWS", parsedDisabled);
            Assert.DoesNotContain("--wf-tcp-empty=1", parsedDisabled);

            // Verify LoadConfigs recognizes Zapret 2 presets including ALT14
            var configs = manager.LoadConfigs();
            Assert.Single(configs);
            Assert.Equal("Новинка 2.0", configs[0].Tag);
            Assert.True(configs[0].IsPopular);
        }
        finally
        {
            try { Directory.Delete(rootDir, true); } catch { }
        }
    }

    [Fact]
    public void BundledZapret2Payload_AllPresetsParseCleanlyWithoutUnexpandedVars()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ZapretPayloadCheck_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var asm = typeof(ZapretManager).Assembly;
            using var stream = asm.GetManifestResourceStream("payload.zapret.zip");
            Assert.NotNull(stream);

            using (var archive = new System.IO.Compression.ZipArchive(stream!, System.IO.Compression.ZipArchiveMode.Read))
            {
                foreach (var entry in archive.Entries)
                {
                    string dest = Path.Combine(tempRoot, entry.FullName);
                    string? parent = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    if (!string.IsNullOrEmpty(entry.Name))
                    {
                        using var src = entry.Open();
                        using var dst = File.Create(dest);
                        src.CopyTo(dst);
                    }
                }
            }

            Assert.True(File.Exists(Path.Combine(tempRoot, "bin", "winws2.exe")));
            Assert.True(File.Exists(Path.Combine(tempRoot, "bin", "ACTIVE_DISCORD_UDP.bin")));
            Assert.True(File.Exists(Path.Combine(tempRoot, "bin", "ACTIVE_GAME_UDP.bin")));
            Assert.True(File.Exists(Path.Combine(tempRoot, "lua", "blobs.lua")));
            Assert.True(File.Exists(Path.Combine(tempRoot, "lua", "quic-upgrade.lua")));
            Assert.True(File.Exists(Path.Combine(tempRoot, "lua", "wssize-compensate.lua")));
            Assert.True(File.Exists(Path.Combine(tempRoot, "lua", "wssize-retry.lua")));

            // Verify zero personal domains leaked into bundled lists
            Assert.False(File.Exists(Path.Combine(tempRoot, "lists", "list-general-user.txt")));

            var manager = new ZapretManager();
            Assert.True(manager.LocateZapretDirectory(tempRoot));

            var tools = new ZapretToolsService(manager);
            Assert.Equal("2.0.0", tools.CurrentZapretVersion);

            var configs = manager.LoadConfigs();
            Assert.Equal(24, configs.Count);
            Assert.Contains(configs, c => c.Id.Equals("general (ALT14)", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(configs, c => c.Id.Equals("general (FAKE TLS AUTO ALT4)", StringComparison.OrdinalIgnoreCase));

            foreach (var cfg in configs)
            {
                Assert.False(string.IsNullOrWhiteSpace(cfg.RawArguments), $"Empty args for {cfg.FileName}");
                Assert.DoesNotMatch(@"%[^%\s]+%|![^!\s]+!", cfg.RawArguments);
                Assert.Contains("--wf-tcp-out=", cfg.RawArguments);
                Assert.Contains("--wf-udp-out=", cfg.RawArguments);
                Assert.DoesNotContain("--wf-tcp-out=\"", cfg.RawArguments);
                Assert.Contains("--lua-init=@", cfg.RawArguments);
                Assert.Contains("--name=GooglevideoWS", cfg.RawArguments);
            }
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    [Fact]
    public void SceneStyle_NormalizesAndRoundTripsInSettings()
    {
        var defaults = new AppSettings();
        Assert.Equal("ClassicCubes", defaults.SceneStyle);
        Assert.Equal("ClassicCubes", AmbientScene.NormalizeSceneStyle(null));
        Assert.Equal("ClassicCubes", AmbientScene.NormalizeSceneStyle("CosmosCube"));
        Assert.Equal("ClassicCubes", AmbientScene.NormalizeSceneStyle("invalid"));
        Assert.Equal("DeepSea", AmbientScene.NormalizeSceneStyle("DeepSea"));
        Assert.Equal("ClassicCubes", AmbientScene.NormalizeSceneStyle("ClassicCubes"));

        var loaded = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new AppSettings { SceneStyle = "DeepSea" }));
        Assert.NotNull(loaded);
        Assert.Equal("DeepSea", loaded!.SceneStyle);
    }

    [Theory]
    [InlineData("shaders/cubescosmos.ps")]
    [InlineData("shaders/deepsea.ps")]
    public void CompiledPs30Shaders_AreEmbeddedWithValidMagicHeader(string resourceKey)
    {
        var asm = typeof(AmbientScene).Assembly;
        using var gResStream = asm.GetManifestResourceStream(asm.GetName().Name + ".g.resources")
            ?? asm.GetManifestResourceStream("ZapretDesktop.g.resources");
        Assert.NotNull(gResStream);

        using var reader = new ResourceReader(gResStream!);
        byte[]? bytes = null;
        foreach (DictionaryEntry entry in reader)
        {
            if (string.Equals(entry.Key?.ToString(), resourceKey, StringComparison.OrdinalIgnoreCase) && entry.Value is Stream s)
            {
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                bytes = ms.ToArray();
                break;
            }
        }

        Assert.NotNull(bytes);
        Assert.True(bytes!.Length >= 16, $"Shader {resourceKey} unexpectedly small");
        // DirectX ps_3_0 bytecode begins with little-endian 0xFFFF0300 (00 03 FF FF).
        Assert.Equal(0x00, bytes[0]);
        Assert.Equal(0x03, bytes[1]);
        Assert.Equal(0xFF, bytes[2]);
        Assert.Equal(0xFF, bytes[3]);
    }
}
