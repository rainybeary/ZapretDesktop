using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ZapretGUI.Services;

public class TelegramProxyConfig
{
    public string Secret { get; set; } = string.Empty;
    public int Port { get; set; } = 1443;
    public bool EnableCfProxy { get; set; } = true;
    public bool EnableH2 { get; set; } = true;
    public string CustomCfDomain { get; set; } = string.Empty;
    public string CustomCfWorkerDomain { get; set; } = string.Empty;
    public bool AutoStartWithApp { get; set; } = false;

    public TelegramProxyConfig Clone() => new()
    {
        Secret = Secret,
        Port = Port,
        EnableCfProxy = EnableCfProxy,
        EnableH2 = EnableH2,
        CustomCfDomain = CustomCfDomain,
        CustomCfWorkerDomain = CustomCfWorkerDomain,
        AutoStartWithApp = AutoStartWithApp
    };

    public bool RuntimeEquals(TelegramProxyConfig? other)
    {
        if (other == null) return false;
        return Port == other.Port &&
               string.Equals(Secret, other.Secret, StringComparison.Ordinal) &&
               EnableCfProxy == other.EnableCfProxy &&
               EnableH2 == other.EnableH2 &&
               string.Equals(CustomCfDomain, other.CustomCfDomain, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(CustomCfWorkerDomain, other.CustomCfWorkerDomain, StringComparison.OrdinalIgnoreCase);
    }
}

public class AppSettings
{
    public string SelectedConfigId { get; set; } = "general (ALT)";
    public ExecutionMode Mode { get; set; } = ExecutionMode.Standalone;
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoStartWithWindows { get; set; } = false;
    public bool AutoStartProtectionWithApp { get; set; } = true;
    public bool AutoPauseOnVpn { get; set; } = true;
    public string CustomZapretPath { get; set; } = string.Empty;

    // TCP Timestamps management (netsh)
    public bool ManageTcpTimestamps { get; set; } = true;
    public bool TcpTimestampsEnabledByApp { get; set; } = false;

    // Telegram MTProto Proxy Integration
    public TelegramProxyConfig TelegramProxy { get; set; } = new();

    // Customization & Appearance
    public string AppThemeColor { get; set; } = "#070B14";      // Global app theme & title bar background
    public string UiTheme { get; set; } = "Dark"; // Material You inspired Light / Dark theme
    public string WaveColor { get; set; } = "#00D2FF";          // Liquid silk wave color
    public string AccentColor { get; set; } = "#38BDF8";        // Primary accent color (buttons, indicators)
    public string WavePreset { get; set; } = "Cyan";         // Cyan, Emerald, Violet, Sunset, Ruby, Sapphire, Monochrome
    public string MenuTheme { get; set; } = "Space";         // Space, OledBlack, Slate, CyberPurple, Emerald, Sunset
    public string MenuAccent { get; set; } = "Sky";          // Sky, Emerald, Violet, Orange, Crimson, White
    public string FontChoice { get; set; } = "Segoe";        // Segoe, Inter
    public string TextRenderingMode { get; set; } = "Grayscale"; // Grayscale, ClearType
    public bool ShowTelemetryStats { get; set; } = true;     // Show/Hide Uptime & RAM card
    public bool IsWaveBlurEnabled { get; set; } = false;     // Soft diffuse glow / gaussian blur on wave
    public double WaveBlurRadius { get; set; } = 16.0;       // Blur radius (0 to 30)

    // Визуальные эффекты (каждый можно выключить в настройках)
    public string UiAccent { get; set; } = "Amethyst";   // Amethyst, Steel, Graphite
    public bool EffectAmbientGlow { get; set; } = true;   // фоновая сцена с 3D-кубами
    public bool EffectWave { get; set; } = true;          // световые полосы за рифлёным стеклом
    public bool EffectEsp { get; set; } = true;           // ESP-рамки вокруг кубов
    public bool EffectCardGlow { get; set; } = true;      // подсветка границ карточек под курсором
    public bool EffectAnimations { get; set; } = true;    // анимации интерфейса (переходы, пульс)
    public System.Collections.Generic.List<string> RecentColors { get; set; } = new()
    {
        "#070B14", "#000000", "#0A1128", "#00D2FF", "#38BDF8", "#10B981", "#A855F7", "#F97316"
    };
}

public class SettingsManager
{
    private static readonly string SettingsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ZapretGUI");

    private static readonly string SettingsFile = Path.Combine(SettingsDir, "settings.json");
    private static readonly string BackupFile = Path.Combine(SettingsDir, "settings.json.bak");
    private static readonly string TempFile = Path.Combine(SettingsDir, "settings.json.tmp");

    private const string TaskName = "ZapretDesktopAutorun";
    private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "ZapretGUI";

    private readonly object _saveLock = new();

    public AppSettings Current { get; private set; } = new();
    public string? LastError { get; private set; }

    public void Load()
    {
        LastError = null;
        try
        {
            if (File.Exists(SettingsFile))
            {
                try
                {
                    string json = File.ReadAllText(SettingsFile);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                    if (loaded != null)
                    {
                        Current = loaded;
                    }
                }
                catch (Exception ex)
                {
                    string corruptBackup = Path.Combine(SettingsDir, $"settings.json.corrupt_{DateTime.Now:yyyyMMdd_HHmmss}");
                    try { File.Copy(SettingsFile, corruptBackup, overwrite: true); } catch { }

                    if (File.Exists(BackupFile))
                    {
                        try
                        {
                            string backupJson = File.ReadAllText(BackupFile);
                            var backupLoaded = JsonSerializer.Deserialize<AppSettings>(backupJson);
                            if (backupLoaded != null)
                            {
                                Current = backupLoaded;
                                LastError = $"Основной файл настроек был повреждён ({ex.Message}) и восстановлен из резервной копии.";
                            }
                        }
                        catch
                        {
                            LastError = $"Файлы настроек повреждены ({ex.Message}), загружены параметры по умолчанию.";
                        }
                    }
                    else
                    {
                        LastError = $"Файл настроек повреждён ({ex.Message}), применены параметры по умолчанию.";
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LastError = $"Ошибка доступа к файлу настроек: {ex.Message}";
        }

        // Ensure Telegram proxy config
        if (Current.TelegramProxy == null)
        {
            Current.TelegramProxy = new TelegramProxyConfig();
        }

        if (string.IsNullOrWhiteSpace(Current.TelegramProxy.Secret) ||
            Current.TelegramProxy.Secret.Length != 32 ||
            !Regex.IsMatch(Current.TelegramProxy.Secret, "^[0-9a-fA-F]{32}$"))
        {
            byte[] secretBytes = new byte[16];
            RandomNumberGenerator.Fill(secretBytes);
            Current.TelegramProxy.Secret = Convert.ToHexString(secretBytes).ToLowerInvariant();
            Save();
        }

        // Sync with actual system state (Task Scheduler or Registry)
        Current.AutoStartWithWindows = IsAutoStartEnabled();
    }

    public bool Save() => Save(out _);

    public bool Save(out string? error)
    {
        error = null;
        lock (_saveLock)
        {
            try
            {
                if (!Directory.Exists(SettingsDir))
                {
                    Directory.CreateDirectory(SettingsDir);
                }

                string json = JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true });

                using (var fs = new FileStream(
                    TempFile,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    4096,
                    FileOptions.WriteThrough))
                using (var sw = new StreamWriter(fs, System.Text.Encoding.UTF8))
                {
                    sw.Write(json);
                    sw.Flush();
                    fs.Flush(true);
                }

                if (File.Exists(SettingsFile))
                {
                    File.Replace(TempFile, SettingsFile, BackupFile, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(TempFile, SettingsFile);
                }

                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                LastError = $"Ошибка сохранения настроек: {ex.Message}";
                try { if (File.Exists(TempFile)) File.Delete(TempFile); } catch { }
                return false;
            }
        }
    }

    public bool IsAutoStartEnabled()
    {
        return IsTaskSchedulerAutoStartEnabled();
    }

    public (bool Success, string? Error) SetAutoStart(bool enable)
    {
        string exePath = Environment.ProcessPath ?? "";
        if (string.IsNullOrEmpty(exePath))
        {
            return (false, "Не удалось определить путь к исполняемому файлу приложения.");
        }

        // Clean registry Run key if any exists
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, true);
            key?.DeleteValue(AppName, false);
        }
        catch { }

        try
        {
            if (enable)
            {
                string workDir = Path.GetDirectoryName(exePath) ?? AppDomain.CurrentDomain.BaseDirectory;
                string escapedExe = exePath.Replace("'", "''");
                string escapedDir = workDir.Replace("'", "''");

                string psCommand =
                    $"$action = New-ScheduledTaskAction -Execute '{escapedExe}' -Argument '--tray' -WorkingDirectory '{escapedDir}'; " +
                    $"$trigger = New-ScheduledTaskTrigger -AtLogOn; " +
                    $"$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero); " +
                    $"Register-ScheduledTask -TaskName '{TaskName}' -Action $action -Trigger $trigger -Settings $settings -RunLevel Highest -Force";

                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psCommand));

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-NonInteractive");
                psi.ArgumentList.Add("-WindowStyle");
                psi.ArgumentList.Add("Hidden");
                psi.ArgumentList.Add("-EncodedCommand");
                psi.ArgumentList.Add(encoded);
                using var p = Process.Start(psi);
                if (p == null) return (false, "Не удалось запустить powershell для регистрации задачи.");
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit(5000);
                if (p.ExitCode != 0)
                {
                    return (false, string.IsNullOrWhiteSpace(stderr) ? $"PowerShell завершился с кодом {p.ExitCode}" : stderr.Trim());
                }
                return (true, null);
            }
            else
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = $"/delete /tn \"{TaskName}\" /f",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                using var p = Process.Start(psi);
                if (p == null) return (false, "Не удалось запустить schtasks.");
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit(3000);
                // ExitCode 0 = success, 1 = task not found (also fine when disabling)
                if (p.ExitCode != 0 && !stderr.Contains("не удается найти") && !stderr.Contains("cannot find"))
                {
                    return (false, string.IsNullOrWhiteSpace(stderr) ? $"schtasks завершился с кодом {p.ExitCode}" : stderr.Trim());
                }
                return (true, null);
            }
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static bool IsTaskSchedulerAutoStartEnabled()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/query /tn \"{TaskName}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(2000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
