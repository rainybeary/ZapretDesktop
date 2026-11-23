using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace ZapretGUI.Services;

public class ZapretToolsService
{
    private readonly ZapretManager _manager;
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public string ZapretRoot => _manager.ZapretRootPath;
    public string UtilsDir => Path.Combine(ZapretRoot, "utils");
    public string ListsDir => Path.Combine(ZapretRoot, "lists");
    public string BinDir => Path.Combine(ZapretRoot, "bin");

    public ZapretToolsService(ZapretManager manager)
    {
        _manager = manager;
    }

    #region 1. GAME FILTER (Пункт 4 service.bat)

    public (string mode, string tcpRange, string udpRange, string status) GetGameFilter()
    {
        string flagFile = Path.Combine(UtilsDir, "game_filter.enabled");
        string mode = "disabled";
        string tcp = "1024-65535";
        string udp = "1024-65535";
        string status = "disabled";

        if (!File.Exists(flagFile))
            return (mode, tcp, udp, status);

        try
        {
            var lines = File.ReadAllLines(flagFile);
            foreach (var line in lines)
            {
                var parts = line.Split('=', 2);
                if (parts.Length == 2)
                {
                    string k = parts[0].Trim().ToLowerInvariant();
                    string v = parts[1].Trim();
                    if (k == "mode") mode = v.ToLowerInvariant();
                    else if (k == "tcp" && !string.IsNullOrEmpty(v)) tcp = v;
                    else if (k == "udp" && !string.IsNullOrEmpty(v)) udp = v;
                }
            }

            if (mode == "all") status = "enabled (TCP and UDP)";
            else if (mode == "tcp") status = "enabled (TCP)";
            else if (mode == "udp") status = "enabled (UDP)";
            else status = "disabled";
        }
        catch { }

        return (mode, tcp, udp, status);
    }

    public bool SaveGameFilter(string mode, string tcpRange, string udpRange, out string? error)
    {
        error = null;
        string flagFile = Path.Combine(UtilsDir, "game_filter.enabled");
        try
        {
            if (!Directory.Exists(UtilsDir)) Directory.CreateDirectory(UtilsDir);

            if (mode == "disabled")
            {
                if (File.Exists(flagFile))
                {
                    File.Delete(flagFile);
                }
                return true;
            }

            string content = $"mode={mode}\ntcp={tcpRange}\nudp={udpRange}\n";
            string tmp = Path.Combine(UtilsDir, $".game_filter.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(tmp, content);
            File.Move(tmp, flagFile, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public void SaveGameFilter(string mode, string tcpRange, string udpRange) =>
        SaveGameFilter(mode, tcpRange, udpRange, out _);

    #endregion

    #region 2. IPSET FILTER (Пункт 5 service.bat)

    public string GetIpsetStatus()
    {
        string listFile = Path.Combine(ListsDir, "ipset-all.txt");
        if (!File.Exists(listFile)) return "none";

        try
        {
            string content = File.ReadAllText(listFile);
            if (string.IsNullOrWhiteSpace(content)) return "any";
            if (content.Contains("203.0.113.113/32")) return "none";
            return "loaded";
        }
        catch
        {
            return "none";
        }
    }

    public async Task<bool> SetIpsetModeAsync(string targetMode)
    {
        string listFile = Path.Combine(ListsDir, "ipset-all.txt");
        string backupFile = Path.Combine(ListsDir, "ipset-all.txt.backup");

        if (!Directory.Exists(ListsDir)) Directory.CreateDirectory(ListsDir);

        try
        {
            string current = GetIpsetStatus();
            if (current == targetMode) return true;

            if (targetMode == "none")
            {
                if (File.Exists(listFile) && current == "loaded")
                {
                    File.Copy(listFile, backupFile, true);
                }
                File.WriteAllText(listFile, "203.0.113.113/32\n");
                return true;
            }
            else if (targetMode == "any")
            {
                if (File.Exists(listFile) && current == "loaded")
                {
                    File.Copy(listFile, backupFile, true);
                }
                File.WriteAllText(listFile, "");
                return true;
            }
            else if (targetMode == "loaded")
            {
                bool isBackupValid = false;
                if (File.Exists(backupFile))
                {
                    string backupContent = File.ReadAllText(backupFile);
                    if (!string.IsNullOrWhiteSpace(backupContent) && !backupContent.Contains("203.0.113.113/32", StringComparison.OrdinalIgnoreCase))
                    {
                        isBackupValid = true;
                    }
                }

                if (isBackupValid)
                {
                    File.Copy(backupFile, listFile, true);
                    return true;
                }
                else
                {
                    return await UpdateIpsetListAsync();
                }
            }
        }
        catch { }
        return false;
    }

    public async Task<bool> UpdateIpsetListAsync()
    {
        string listFile = Path.Combine(ListsDir, "ipset-all.txt");
        string backupFile = Path.Combine(ListsDir, "ipset-all.txt.backup");
        string url = "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/refs/heads/main/.service/ipset-service.txt";

        try
        {
            if (!Directory.Exists(ListsDir)) Directory.CreateDirectory(ListsDir);

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var res = await _http.SendAsync(req);
            if (res.IsSuccessStatusCode)
            {
                string content = await res.Content.ReadAsStringAsync();
                await File.WriteAllTextAsync(listFile, content);
                await File.WriteAllTextAsync(backupFile, content);
                return true;
            }
        }
        catch { }
        return false;
    }

    #endregion

    #region 3. AUTO-UPDATE CHECK (Пункт 6 service.bat)

    public bool IsAutoUpdateCheckEnabled()
    {
        string flagFile = Path.Combine(UtilsDir, "check_updates.enabled");
        return File.Exists(flagFile);
    }

    public void SetAutoUpdateCheck(bool enable)
    {
        string flagFile = Path.Combine(UtilsDir, "check_updates.enabled");
        if (!Directory.Exists(UtilsDir)) Directory.CreateDirectory(UtilsDir);

        if (enable)
        {
            if (!File.Exists(flagFile)) File.WriteAllText(flagFile, "ENABLED\n");
        }
        else
        {
            if (File.Exists(flagFile))
            {
                try { File.Delete(flagFile); } catch { }
            }
        }
    }

    public string CurrentZapretVersion
    {
        get
        {
            try
            {
                if (!string.IsNullOrEmpty(_manager.ZapretRootPath))
                {
                    string verFile = Path.Combine(_manager.ZapretRootPath, ".service", "version.txt");
                    if (File.Exists(verFile))
                    {
                        string v = File.ReadAllText(verFile).Trim();
                        if (!string.IsNullOrEmpty(v)) return v;
                    }
                }
            }
            catch { }
            return "1.10.4";
        }
    }

    public async Task<(bool hasUpdate, string latestVersion, string url, string? error)> CheckForUpdatesAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/latest");
            req.Headers.UserAgent.ParseAdd("ZapretGUI");
            using var res = await _http.SendAsync(req);
            if (res.IsSuccessStatusCode)
            {
                string json = await res.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("tag_name", out var tag))
                {
                    string latest = tag.GetString()?.TrimStart('v', 'V') ?? "";
                    string htmlUrl = doc.RootElement.TryGetProperty("html_url", out var u) ? (u.GetString() ?? "") : "";

                    bool isNew;
                    if (Version.TryParse(latest, out var latestVer) && Version.TryParse(CurrentZapretVersion?.TrimStart('v', 'V'), out var currentVer))
                    {
                        isNew = latestVer > currentVer;
                    }
                    else
                    {
                        isNew = !string.IsNullOrEmpty(latest) && !latest.Equals(CurrentZapretVersion?.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase);
                    }
                    return (isNew, latest, htmlUrl, null);
                }
                return (false, "", "", "Не удалось прочитать версию в ответе сервера");
            }
            return (false, "", "", $"HTTP {(int)res.StatusCode} {res.ReasonPhrase}");
        }
        catch (Exception ex)
        {
            return (false, "", "", ex.Message);
        }
    }

    #endregion

    #region 4. REPLACE ACTIVE FAKES (Пункт 7 service.bat)

    public List<string> GetAvailableFakes()
    {
        if (!Directory.Exists(BinDir)) return new List<string>();

        return Directory.GetFiles(BinDir, "*.bin")
            .Select(Path.GetFileName)
            .Where(f => !string.IsNullOrEmpty(f) && !f.StartsWith("ACTIVE_", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f)
            .ToList()!;
    }

    public string GetCurrentFakeName(string activeFileName)
    {
        string target = Path.Combine(BinDir, activeFileName);
        if (!File.Exists(target)) return "(не найден)";

        string targetHash = ComputeSha256(target);
        var fakes = GetAvailableFakes();

        foreach (var fake in fakes)
        {
            string fakePath = Path.Combine(BinDir, fake);
            if (ComputeSha256(fakePath) == targetHash)
            {
                return fake;
            }
        }

        return "(пользовательский)";
    }

    public bool SetActiveFake(string activeTargetFileName, string sourceFakeFileName)
    {
        string activePath = Path.Combine(BinDir, activeTargetFileName);
        string sourcePath = Path.Combine(BinDir, sourceFakeFileName);

        if (!File.Exists(sourcePath)) return false;

        try
        {
            File.Copy(sourcePath, activePath, true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ComputeSha256(string filePath)
    {
        try
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(filePath);
            byte[] hash = sha.ComputeHash(stream);
            return BitConverter.ToString(hash).Replace("-", "").ToUpperInvariant();
        }
        catch
        {
            return string.Empty;
        }
    }

    #endregion

    #region 5. DISCORD CACHE CLEARING & CONFLICT DIAGNOSTICS

    public (int killed, int cleaned) ClearDiscordCache()
    {
        int killed = 0;
        int cleaned = 0;

        string[] procNames = { "Discord", "DiscordPTB", "DiscordCanary", "DiscordDevelopment" };
        foreach (var name in procNames)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(1000);
                    killed++;
                }
                catch { }
                finally
                {
                    p.Dispose();
                }
            }
        }

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] dirs = {
            Path.Combine(appData, "discord"),
            Path.Combine(appData, "discordptb"),
            Path.Combine(appData, "discordcanary"),
            Path.Combine(appData, "discorddevelopment")
        };

        foreach (var dir in dirs)
        {
            if (Directory.Exists(dir))
            {
                string[] subDirs = { "Cache", "Code Cache", "GPUCache" };
                foreach (var sub in subDirs)
                {
                    string target = Path.Combine(dir, sub);
                    if (Directory.Exists(target))
                    {
                        try
                        {
                            Directory.Delete(target, true);
                            cleaned++;
                        }
                        catch { }
                    }
                }
            }
        }

        return (killed, cleaned);
    }

    public List<string> CheckSystemConflicts()
    {
        var conflicts = new List<string>();
        var procMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "KillerNetworkService", "Killer Network Service (блокирует WinDivert драйвер)" },
            { "KillerService", "Killer Control Center" },
            { "SmartByteNetworkService", "SmartByte Network Service (вызывает сбои в сети)" },
            { "SmartByte", "Dell SmartByte" },
            { "AdguardSvc", "AdGuard (WFP драйвер AdGuard конфликтует с перехватом пакетов)" },
            { "Adguard", "AdGuard Desktop" },
            { "ROG GameFirst", "ASUS ROG GameFirst" },
            { "GameFirst", "ASUS GameFirst" },
            { "cFosSpeed", "cFosSpeed Traffic Shaping" },
            { "RTSS", "RivaTuner Statistics Server (может конфликтовать с сетевыми хуками)" }
        };

        foreach (var kvp in procMap)
        {
            try
            {
                var procs = Process.GetProcessesByName(kvp.Key);
                if (procs.Length > 0)
                {
                    conflicts.Add(kvp.Value);
                }
                foreach (var p in procs) p.Dispose();
            }
            catch { }
        }

        string[] conflictServices = { "GoodbyeDPI", "Killer", "SmartByte", "TracSrvWrapper", "EPWD" };
        foreach (var svc in conflictServices)
        {
            try
            {
                using var sc = new System.ServiceProcess.ServiceController(svc);
                if (sc.Status == System.ServiceProcess.ServiceControllerStatus.Running)
                {
                    conflicts.Add($"Служба Windows: {svc} (активна, рекомендуется остановить)");
                }
            }
            catch { }
        }

        return conflicts;
    }

    #endregion
}
