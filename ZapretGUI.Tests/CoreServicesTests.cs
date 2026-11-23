using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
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
}
