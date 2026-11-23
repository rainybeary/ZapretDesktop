using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using ZapretGUI.Models;

namespace ZapretGUI.Services;

public enum ExecutionMode
{
    Standalone,
    WindowsService
}

public class ZapretManager
{
    private const string ZapretServiceName = "zapret";
    private const string ZapretServiceRegKey = @"SYSTEM\CurrentControlSet\Services\zapret";
    private const string OwnershipRegValue = "ZapretDesktopOwned";

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private Process? _winwsProcess;
    private Process? _batProcess;
    private DateTime? _startTime;
    private ZapretConfig? _activeConfig;
    private volatile bool _stopRequested;

    public event Action<string>? LogMessage;
    public event Action<bool>? StateChanged;
    public event Action<int>? UnexpectedExit;
    public event Action<bool>? TcpTimestampsOwnershipChanged;

    public string ZapretRootPath { get; private set; } = string.Empty;
    public string BinPath => Path.Combine(ZapretRootPath, "bin");
    public string ListsPath => Path.Combine(ZapretRootPath, "lists");
    public string UtilsPath => Path.Combine(ZapretRootPath, "utils");
    public string WinwsExePath => Path.Combine(BinPath, "winws.exe");

    public ExecutionMode Mode { get; set; } = ExecutionMode.Standalone;
    public bool ManageTcpTimestamps { get; set; } = true;
    public bool TcpTimestampsEnabledByApp { get; set; }
    public ZapretConfig? ActiveConfig => _activeConfig;
    public string? LastError { get; private set; }

    public bool IsRunning
    {
        get
        {
            if (_winwsProcess != null)
            {
                try { if (!_winwsProcess.HasExited) return true; } catch { }
            }
            if (_batProcess != null)
            {
                try { if (!_batProcess.HasExited) return true; } catch { }
            }
            if (Mode == ExecutionMode.WindowsService && IsOurZapretService())
            {
                return IsServiceRunning(ZapretServiceName);
            }
            return false;
        }
    }

    public TimeSpan Uptime => (_startTime != null && IsRunning) ? DateTime.Now - _startTime.Value : TimeSpan.Zero;

    public long MemoryUsageBytes
    {
        get
        {
            long total = 0;
            if (_winwsProcess != null)
            {
                try
                {
                    if (!_winwsProcess.HasExited)
                    {
                        _winwsProcess.Refresh();
                        total += _winwsProcess.WorkingSet64;
                    }
                }
                catch { }
            }
            if (_batProcess != null)
            {
                try
                {
                    if (!_batProcess.HasExited)
                    {
                        _batProcess.Refresh();
                        total += _batProcess.WorkingSet64;
                    }
                }
                catch { }
            }
            if (total == 0 && Mode == ExecutionMode.WindowsService && IsOurZapretService())
            {
                foreach (var p in Process.GetProcessesByName("winws"))
                {
                    try
                    {
                        if (ProcessOwnershipHelper.PathsEqual(ProcessOwnershipHelper.GetProcessExecutablePath(p.Id), WinwsExePath))
                            total += p.WorkingSet64;
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            return total;
        }
    }

    public ZapretManager()
    {
        LocateZapretDirectory();
    }

    public bool LocateZapretDirectory(string? customPath = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(customPath))
            candidates.Add(customPath);

        candidates.Add(PayloadExtractor.ZapretRuntimePath);
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ZapretDesktop", "runtime", "zapret"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZapretDesktop", "runtime", "zapret"));

#if DEBUG
        string appDir = AppDomain.CurrentDomain.BaseDirectory;
        if (File.Exists(Path.Combine(appDir, "bin", "winws.exe")))
        {
            candidates.Add(appDir);
        }

        var searchRoots = new List<string> { appDir };
        try
        {
            var parent = Directory.GetParent(appDir)?.FullName;
            if (parent != null) searchRoots.Add(parent);
            var parent4 = Path.GetFullPath(Path.Combine(appDir, "..", "..", "..", ".."));
            if (Directory.Exists(parent4) && !searchRoots.Contains(parent4)) searchRoots.Add(parent4);
        }
        catch { }

        foreach (var root in searchRoots)
        {
            try
            {
                if (Directory.Exists(root))
                {
                    var directUI = Path.Combine(root, "ZapretUI");
                    if (Directory.Exists(directUI)) candidates.Add(directUI);

                    var subsUI = Directory.GetDirectories(root, "ZapretUI*")
                        .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);
                    candidates.AddRange(subsUI);

                    var subs = Directory.GetDirectories(root, "zapret*")
                        .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);
                    candidates.AddRange(subs);
                }
            }
            catch { }
        }
#endif

        foreach (var path in candidates)
        {
            try
            {
                string full = Path.GetFullPath(path);
                if (Directory.Exists(full) && File.Exists(Path.Combine(full, "bin", "winws.exe")))
                {
                    ZapretRootPath = full;
                    Log($"[+] Найдена рабочая папка Zapret: {ZapretRootPath}");
                    return true;
                }
            }
            catch { }
        }

        Log("[-] Папка Zapret не найдена.");
        return false;
    }

    public void SyncExistingServiceState(IEnumerable<ZapretConfig> configs)
    {
        if (Mode != ExecutionMode.WindowsService || !IsOurZapretService() || !IsServiceRunning(ZapretServiceName))
            return;

        _startTime ??= DateTime.Now;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(ZapretServiceRegKey, false);
            if (key?.GetValue("zapret-discord-youtube") is string cfgId && !string.IsNullOrWhiteSpace(cfgId))
                _activeConfig = configs.FirstOrDefault(c => c.Id == cfgId);
        }
        catch { }
    }

    public List<ZapretConfig> LoadConfigs()
    {
        var configs = new List<ZapretConfig>();
        if (!Directory.Exists(ZapretRootPath)) return configs;

        var batFiles = Directory.GetFiles(ZapretRootPath, "*.bat")
            .Where(f => !Path.GetFileName(f).StartsWith("service", StringComparison.OrdinalIgnoreCase)
                     && !Path.GetFileName(f).StartsWith("Запустить", StringComparison.OrdinalIgnoreCase)
                     && !Path.GetFileName(f).StartsWith("start", StringComparison.OrdinalIgnoreCase))
            .OrderBy(Path.GetFileName)
            .ToList();

        foreach (var bat in batFiles)
        {
            string fileName = Path.GetFileName(bat);
            string id = Path.GetFileNameWithoutExtension(bat);
            configs.Add(new ZapretConfig
            {
                Id = id,
                FileName = fileName,
                FullPath = bat,
                DisplayName = FormatDisplayName(id),
                Description = GetDescription(id),
                Tag = GetTag(id),
                TagColor = GetTagColor(id),
                IsPopular = IsPopularPreset(id),
                RawArguments = ParseWinwsArguments(bat)
            });
        }

        return configs.OrderByDescending(c => c.IsPopular).ThenBy(c => c.DisplayName).ToList();
    }

    public async Task<bool> StartAsync(ZapretConfig config, CancellationToken ct = default)
    {
        await _lifecycleLock.WaitAsync(ct);
        try { return await StartInternalAsync(config, ct); }
        finally { _lifecycleLock.Release(); }
    }

    public async Task<bool> StopAsync()
    {
        await _lifecycleLock.WaitAsync();
        try { return await StopInternalAsync(); }
        finally { _lifecycleLock.Release(); }
    }

    public async Task<bool> SwitchModeAsync(ExecutionMode targetMode, ZapretConfig? configIfRunning, CancellationToken ct = default)
    {
        await _lifecycleLock.WaitAsync(ct);
        try
        {
            bool wasRunning = IsRunning;
            var targetConfig = configIfRunning ?? _activeConfig;
            if (wasRunning) await StopInternalAsync();

            Mode = targetMode;
            Log($"[i] Режим работы переключён на: {(targetMode == ExecutionMode.Standalone ? "Автономный процесс" : "Служба Windows")}.");

            if (wasRunning && targetConfig != null)
                return await StartInternalAsync(targetConfig, ct);

            return true;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task<bool> StartInternalAsync(ZapretConfig config, CancellationToken ct)
    {
        LastError = null;
        _stopRequested = false;

        if (!EnsureTrustedExecutable(config))
            return false;

        Log($"[▶] Запуск стратегии: {config.DisplayName}...");
        await EnsureTcpTimestampsAsync(ct);
        EnsureUserLists();

        return Mode == ExecutionMode.Standalone
            ? await StartStandaloneInternalAsync(config, ct)
            : await StartServiceInternalAsync(config, ct);
    }

    private bool EnsureTrustedExecutable(ZapretConfig config)
    {
        if (!ProcessOwnershipHelper.PathsEqual(ZapretRootPath, PayloadExtractor.ZapretRuntimePath))
            return File.Exists(WinwsExePath);

        if (!PayloadExtractor.VerifyFileAgainstPayload(WinwsExePath, "payload.zapret.zip", "bin/winws.exe", out var winwsErr))
        {
            Log($"[!] {winwsErr} Восстановление из встроенного пакета...");
            PayloadExtractor.RepairPayload("zapret", "payload.zapret.zip", PayloadExtractor.ZapretRuntimePath);
            if (!PayloadExtractor.VerifyFileAgainstPayload(WinwsExePath, "payload.zapret.zip", "bin/winws.exe", out winwsErr))
            {
                LastError = winwsErr ?? "Не удалось подтвердить целостность winws.exe.";
                Log($"[X] {LastError}");
                return false;
            }
        }

        if (!string.IsNullOrEmpty(config.FileName) && File.Exists(config.FullPath))
        {
            if (!PayloadExtractor.VerifyFileAgainstPayload(config.FullPath, "payload.zapret.zip", config.FileName, out var batErr))
            {
                Log($"[!] {batErr} Восстановление пресета...");
                PayloadExtractor.RepairPayload("zapret", "payload.zapret.zip", PayloadExtractor.ZapretRuntimePath);
                if (!PayloadExtractor.VerifyFileAgainstPayload(config.FullPath, "payload.zapret.zip", config.FileName, out batErr))
                {
                    LastError = batErr ?? "Не удалось подтвердить целостность пресета.";
                    Log($"[X] {LastError}");
                    return false;
                }
            }
        }
        return true;
    }

    private async Task<bool> StopInternalAsync(bool notifyStopped = true)
    {
        _stopRequested = true;
        Log("[■] Остановка Zapret и освобождение фильтров...");

        try
        {
            DetachAndKillProcess(ref _winwsProcess);
            DetachAndKillProcess(ref _batProcess);

            if (IsServiceInstalled(ZapretServiceName))
            {
                if (IsOurZapretService())
                {
                    try
                    {
                        using var sc = new ServiceController(ZapretServiceName);
                        if (sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
                        {
                            sc.Stop();
                            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromMilliseconds(2500));
                        }
                    }
                    catch { }

                    if (Mode == ExecutionMode.Standalone)
                        await RunProcessWithTimeoutAsync("sc.exe", new[] { "delete", ZapretServiceName }, 4000);
                }
                else
                {
                    Log("[i] Обнаружена сторонняя служба 'zapret' (не принадлежит ZapretDesktop) — не трогаем.");
                }
            }

            KillOwnedWinwsProcesses();
            await RestoreTcpTimestampsIfChangedAsync();

            _startTime = null;
            _activeConfig = null;
            Log("[✓] Zapret остановлен.");
            if (notifyStopped)
            {
                StateChanged?.Invoke(false);
            }
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log($"[!] Ошибка при остановке: {ex.Message}");
            return false;
        }
    }

    private async Task<bool> StartStandaloneInternalAsync(ZapretConfig config, CancellationToken ct)
    {
        try
        {
            await StopInternalAsync(notifyStopped: false);
            _stopRequested = false;
            ct.ThrowIfCancellationRequested();

            string args = ParseWinwsArguments(config.FullPath);
            if (string.IsNullOrWhiteSpace(args)) args = config.RawArguments;
            config.RawArguments = args;

            if (string.IsNullOrWhiteSpace(args))
            {
                Log("[!] Не удалось распарсить аргументы winws.exe. Пробуем контролируемый запуск через батник...");
                return await StartViaBatAsync(config, ct);
            }

            var psi = new ProcessStartInfo
            {
                FileName = WinwsExePath,
                Arguments = args,
                WorkingDirectory = BinPath,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) Log($"[winws] {e.Data}"); };
            proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) Log($"[winws:err] {e.Data}"); };

            if (!proc.Start())
            {
                proc.Dispose();
                LastError = "Не удалось запустить процесс winws.exe.";
                Log($"[X] {LastError}");
                return false;
            }

            _winwsProcess = proc;
            JobObjectService.Instance.AssignProcess(proc);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            await Task.Delay(800, ct);
            if (proc.HasExited)
            {
                int exitCode = proc.ExitCode;
                DetachAndKillProcess(ref _winwsProcess);
                LastError = $"winws.exe завершился сразу после запуска (код {exitCode}).";
                Log($"[X] {LastError}");
                return false;
            }

            proc.Exited += OnOwnedWinwsExited;
            if (proc.HasExited)
            {
                proc.Exited -= OnOwnedWinwsExited;
                int exitCode = proc.ExitCode;
                DetachAndKillProcess(ref _winwsProcess);
                LastError = $"winws.exe завершился (код {exitCode}).";
                Log($"[X] {LastError}");
                return false;
            }

            _startTime = DateTime.Now;
            _activeConfig = config;
            Log($"[✓] Zapret запущен в фоне (PID: {proc.Id}).");
            StateChanged?.Invoke(true);
            return true;
        }
        catch (OperationCanceledException)
        {
            await StopInternalAsync();
            return false;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log($"[X] Ошибка запуска winws.exe: {ex.Message}");
            return false;
        }
    }

    private async Task<bool> StartViaBatAsync(ZapretConfig config, CancellationToken ct)
    {
        try
        {
            var existingPids = GetOwnedWinwsPids();
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                WorkingDirectory = ZapretRootPath,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add("call");
            psi.ArgumentList.Add(config.FullPath);

            _batProcess = Process.Start(psi);
            if (_batProcess == null)
            {
                LastError = "Не удалось запустить cmd.exe для пресета.";
                Log($"[X] {LastError}");
                return false;
            }
            JobObjectService.Instance.AssignProcess(_batProcess);

            Process? spawnedWinws = null;
            for (int i = 0; i < 16; i++)
            {
                await Task.Delay(150, ct);
                var newPid = GetOwnedWinwsPids().FirstOrDefault(pid => !existingPids.Contains(pid));
                if (newPid > 0)
                {
                    try
                    {
                        var candidate = Process.GetProcessById(newPid);
                        if (!candidate.HasExited)
                        {
                            spawnedWinws = candidate;
                            break;
                        }
                        candidate.Dispose();
                    }
                    catch { }
                }
                if (_batProcess.HasExited && i >= 3) break;
            }

            if (spawnedWinws == null)
            {
                DetachAndKillProcess(ref _batProcess);
                LastError = "Скрипт завершился, но процесс winws.exe не запустился.";
                Log($"[X] {LastError}");
                return false;
            }

            _winwsProcess = spawnedWinws;
            JobObjectService.Instance.AssignProcess(spawnedWinws);
            spawnedWinws.EnableRaisingEvents = true;
            spawnedWinws.Exited += OnOwnedWinwsExited;

            _startTime = DateTime.Now;
            _activeConfig = config;
            Log($"[✓] Zapret запущен через пресет (PID winws: {spawnedWinws.Id}).");
            StateChanged?.Invoke(true);
            return true;
        }
        catch (OperationCanceledException)
        {
            await StopInternalAsync();
            return false;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log($"[X] Ошибка запуска батника: {ex.Message}");
            return false;
        }
    }

    private async Task<bool> StartServiceInternalAsync(ZapretConfig config, CancellationToken ct)
    {
        try
        {
            if (IsServiceInstalled(ZapretServiceName) && !IsOurZapretService())
            {
                LastError = "В системе уже установлена сторонняя служба 'zapret'. Остановите её вручную или используйте автономный режим.";
                Log($"[X] {LastError}");
                return false;
            }

            await StopInternalAsync(notifyStopped: false);
            _stopRequested = false;
            ct.ThrowIfCancellationRequested();

            if (IsServiceInstalled(ZapretServiceName) && IsOurZapretService())
            {
                await RunProcessWithTimeoutAsync("sc.exe", new[] { "delete", ZapretServiceName }, 4000, ct);
                await Task.Delay(250, ct);
            }

            string args = ParseWinwsArguments(config.FullPath);
            if (string.IsNullOrWhiteSpace(args)) args = config.RawArguments;
            config.RawArguments = args;

            if (string.IsNullOrWhiteSpace(args))
            {
                LastError = "Не удалось извлечь аргументы для службы Windows.";
                Log($"[X] {LastError}");
                return false;
            }

            var (createCode, _, createErr) = await RunProcessWithTimeoutAsync("sc.exe", new[]
            {
                "create", ZapretServiceName,
                "binPath=", $"\"{WinwsExePath}\" {args}",
                "DisplayName=", "zapret",
                "start=", "auto"
            }, 5000, ct);

            if (createCode != 0)
            {
                LastError = $"sc create завершился с кодом {createCode}: {createErr.Trim()}";
                Log($"[X] {LastError}");
                return false;
            }

            await RunProcessWithTimeoutAsync("sc.exe", new[] { "description", ZapretServiceName, "Zapret DPI bypass service" }, 3000, ct);

            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(ZapretServiceRegKey, writable: true);
                key?.SetValue("zapret-discord-youtube", config.Id, RegistryValueKind.String);
                key?.SetValue(OwnershipRegValue, 1, RegistryValueKind.DWord);
            }
            catch { }

            var (startCode, _, startErr) = await RunProcessWithTimeoutAsync("sc.exe", new[] { "start", ZapretServiceName }, 6000, ct);
            for (int i = 0; i < 10 && !IsServiceRunning(ZapretServiceName); i++)
            {
                await Task.Delay(200, ct);
            }

            if (IsServiceRunning(ZapretServiceName))
            {
                _startTime = DateTime.Now;
                _activeConfig = config;
                Log("[✓] Служба zapret установлена и запущена.");
                StateChanged?.Invoke(true);
                return true;
            }

            LastError = $"Служба zapret не запустилась (sc start код {startCode}): {startErr.Trim()}";
            Log($"[X] {LastError}");
            return false;
        }
        catch (OperationCanceledException)
        {
            await StopInternalAsync();
            return false;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log($"[X] Ошибка запуска службы: {ex.Message}");
            return false;
        }
    }

    private void OnOwnedWinwsExited(object? sender, EventArgs e)
    {
        if (_stopRequested) return;
        if (sender is not Process proc || !ReferenceEquals(_winwsProcess, proc)) return;

        int exitCode = -1;
        try { exitCode = proc.ExitCode; } catch { }

        _startTime = null;
        _activeConfig = null;
        LastError = $"Процесс winws.exe неожиданно завершился (код {exitCode}).";
        Log($"[X] {LastError}");
        StateChanged?.Invoke(false);
        UnexpectedExit?.Invoke(exitCode);
    }

    private void DetachAndKillProcess(ref Process? proc)
    {
        if (proc == null) return;
        try
        {
            proc.EnableRaisingEvents = false;
            proc.Exited -= OnOwnedWinwsExited;
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(1000);
            }
        }
        catch { }
        finally
        {
            try { proc.Dispose(); } catch { }
            proc = null;
        }
    }

    private HashSet<int> GetOwnedWinwsPids()
    {
        var pids = new HashSet<int>();
        foreach (var p in Process.GetProcessesByName("winws"))
        {
            try
            {
                if (ProcessOwnershipHelper.PathsEqual(ProcessOwnershipHelper.GetProcessExecutablePath(p.Id), WinwsExePath))
                    pids.Add(p.Id);
            }
            catch { }
            finally { p.Dispose(); }
        }
        return pids;
    }

    private void KillOwnedWinwsProcesses()
    {
        foreach (var p in Process.GetProcessesByName("winws"))
        {
            try
            {
                if (ProcessOwnershipHelper.PathsEqual(ProcessOwnershipHelper.GetProcessExecutablePath(p.Id), WinwsExePath))
                {
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(500);
                    }
                }
            }
            catch { }
            finally { p.Dispose(); }
        }
    }

    public bool IsOurZapretService()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(ZapretServiceRegKey, false);
            if (key == null) return false;
            if (key.GetValue(OwnershipRegValue) is int owned && owned == 1) return true;
            if (key.GetValue("ImagePath") is string imagePath)
            {
                if (imagePath.Contains(WinwsExePath, StringComparison.OrdinalIgnoreCase) ||
                    imagePath.Contains(@"ZapretDesktop\runtime\zapret", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static bool IsServiceInstalled(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            _ = sc.Status;
            return true;
        }
        catch { return false; }
    }

    private static bool IsServiceRunning(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch { return false; }
    }

    private async Task EnsureTcpTimestampsAsync(CancellationToken ct)
    {
        if (!ManageTcpTimestamps) return;
        try
        {
            var (code, stdout, _) = await RunProcessWithTimeoutAsync("netsh.exe", new[] { "interface", "tcp", "show", "global" }, 2500, ct);
            if (code != 0) return;

            var tsLine = stdout.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(l => l.Contains("Timestamp", StringComparison.OrdinalIgnoreCase)
                                  || l.Contains("Метки времени", StringComparison.OrdinalIgnoreCase));

            if (tsLine != null &&
                (tsLine.Contains("disabled", StringComparison.OrdinalIgnoreCase)
                 || tsLine.Contains("отключ", StringComparison.OrdinalIgnoreCase)
                 || tsLine.Contains("запрещ", StringComparison.OrdinalIgnoreCase)))
            {
                var (setCode, _, setErr) = await RunProcessWithTimeoutAsync("netsh.exe", new[] { "interface", "tcp", "set", "global", "timestamps=enabled" }, 2500, ct);
                if (setCode == 0)
                {
                    TcpTimestampsEnabledByApp = true;
                    TcpTimestampsOwnershipChanged?.Invoke(true);
                    Log("[i] TCP timestamps включены на время работы Zapret (будут восстановлены при остановке).");
                }
                else
                {
                    Log($"[!] Не удалось включить TCP timestamps: {setErr.Trim()}");
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Log($"[!] Ошибка проверки TCP timestamps: {ex.Message}"); }
    }

    private async Task RestoreTcpTimestampsIfChangedAsync()
    {
        if (!TcpTimestampsEnabledByApp) return;
        try
        {
            var (code, _, err) = await RunProcessWithTimeoutAsync("netsh.exe", new[] { "interface", "tcp", "set", "global", "timestamps=disabled" }, 2500);
            if (code == 0)
            {
                TcpTimestampsEnabledByApp = false;
                TcpTimestampsOwnershipChanged?.Invoke(false);
                Log("[i] TCP timestamps возвращены в исходное состояние (disabled).");
            }
            else
            {
                Log($"[!] Не удалось восстановить TCP timestamps: {err.Trim()}");
            }
        }
        catch (Exception ex) { Log($"[!] Ошибка восстановления TCP timestamps: {ex.Message}"); }
    }

    public static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessWithTimeoutAsync(
        string fileName, IEnumerable<string> args, int timeoutMs, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi);
        if (p == null) return (-1, string.Empty, "Process.Start returned null");

        using var timeoutCts = new CancellationTokenSource(timeoutMs);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        var outTask = p.StandardOutput.ReadToEndAsync(linked.Token);
        var errTask = p.StandardError.ReadToEndAsync(linked.Token);

        try
        {
            await p.WaitForExitAsync(linked.Token);
            var results = await Task.WhenAll(outTask, errTask);
            return (p.ExitCode, results[0], results[1]);
        }
        catch (OperationCanceledException)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            if (ct.IsCancellationRequested) throw;
            return (-1, string.Empty, $"Таймаут выполнения {fileName} ({timeoutMs} мс)");
        }
    }

    public string ParseWinwsArguments(string batFilePath)
    {
        if (!File.Exists(batFilePath)) return string.Empty;
        try
        {
            string normalized = Regex.Replace(File.ReadAllText(batFilePath), @"\^\s*[\r\n]+", " ");
            string? commandLine = null;
            foreach (var raw in normalized.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (line.StartsWith("::", StringComparison.Ordinal) ||
                    line.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("if ", StringComparison.OrdinalIgnoreCase)) continue;

                int idx = line.IndexOf("winws.exe", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0) { commandLine = line[(idx + "winws.exe".Length)..]; break; }
            }
            if (string.IsNullOrWhiteSpace(commandLine)) return string.Empty;

            string binFolder = BinPath.TrimEnd('\\') + "\\";
            string listsFolder = ListsPath.TrimEnd('\\') + "\\";
            var (tcpPort, udpPort) = GetGameFilterPorts();

            string res = commandLine.TrimStart('"', '\'', ' ', '\t').Trim()
                .Replace("%BIN%", binFolder, StringComparison.OrdinalIgnoreCase)
                .Replace("%LISTS%", listsFolder, StringComparison.OrdinalIgnoreCase)
                .Replace("%~dp0bin\\", binFolder, StringComparison.OrdinalIgnoreCase)
                .Replace("%~dp0lists\\", listsFolder, StringComparison.OrdinalIgnoreCase)
                .Replace("%GameFilterTCP%", tcpPort, StringComparison.OrdinalIgnoreCase)
                .Replace("%GameFilterUDP%", udpPort, StringComparison.OrdinalIgnoreCase)
                .Replace("%GameFilter%", tcpPort, StringComparison.OrdinalIgnoreCase)
                .Replace("!GameFilter!", tcpPort, StringComparison.OrdinalIgnoreCase)
                .Trim();

            // Если в binFolder или listsFolder есть пробел, а параметр вида --hostlist=%LISTS%file.txt не обёрнут в кавычки, оборачиваем значение пути в кавычки
            res = Regex.Replace(res, @"(?<=^|\s)(--[a-zA-Z0-9_\-]+)=([^""\r\n]*?\s[^""\r\n]*?)(?=\s+--|\s*$)",
                m => $"{m.Groups[1].Value}=\"{m.Groups[2].Value.Trim()}\"");

            return res;
        }
        catch (Exception ex)
        {
            Log($"[!] Ошибка парсинга {batFilePath}: {ex.Message}");
            return string.Empty;
        }
    }

    public (string Mode, string TcpRange, string UdpRange, string Status) GetGameFilterInfo()
    {
        string flagFile = Path.Combine(UtilsPath, "game_filter.enabled");
        if (!File.Exists(flagFile)) return ("disabled", "1024-65535", "1024-65535", "disabled");

        string mode = "disabled", tcp = "1024-65535", udp = "1024-65535";
        try
        {
            foreach (var line in File.ReadAllLines(flagFile))
            {
                var parts = line.Split('=', 2);
                if (parts.Length != 2) continue;
                string k = parts[0].Trim().ToLowerInvariant(), v = parts[1].Trim();
                if (k == "mode") mode = v.ToLowerInvariant();
                if (k == "tcp" && !string.IsNullOrWhiteSpace(v)) tcp = v;
                if (k == "udp" && !string.IsNullOrWhiteSpace(v)) udp = v;
            }
        }
        catch { }

        string status = mode switch
        {
            "all" => "enabled (TCP and UDP)",
            "tcp" => "enabled (TCP)",
            "udp" => "enabled (UDP)",
            _ => "disabled"
        };
        return (mode, tcp, udp, status);
    }

    public (string TcpPort, string UdpPort) GetGameFilterPorts()
    {
        var (mode, tcp, udp, _) = GetGameFilterInfo();
        return mode switch
        {
            "all" => (tcp, udp),
            "tcp" => (tcp, "12"),
            "udp" => ("12", udp),
            _ => ("12", "12")
        };
    }

    private void EnsureUserLists()
    {
        try
        {
            if (!Directory.Exists(ListsPath)) return;
            string excludeUser = Path.Combine(ListsPath, "ipset-exclude-user.txt");
            if (!File.Exists(excludeUser)) File.WriteAllText(excludeUser, "203.0.113.113/32\n");
            string genUser = Path.Combine(ListsPath, "list-general-user.txt");
            if (!File.Exists(genUser)) File.WriteAllText(genUser, "# Custom bypass domains\ndomain.example.abc\n");
            string listExclude = Path.Combine(ListsPath, "list-exclude-user.txt");
            if (!File.Exists(listExclude)) File.WriteAllText(listExclude, "domain.example.abc\n");
        }
        catch { }
    }

    private void Log(string msg) => LogMessage?.Invoke($"[{DateTime.Now:HH:mm:ss}] {msg}");

    private static string FormatDisplayName(string name) => name.ToLowerInvariant() switch
    {
        "general" => "General (Стандартный / Multisplit)",
        "general (alt)" => "ALT 1 (Рекомендуемый для Discord & YT)",
        "general (alt2)" => "ALT 2 (Multisplit + Fake)",
        "general (alt3)" => "ALT 3 (HostFakeSplit)",
        "general (alt4)" => "ALT 4 (Multisplit v4)",
        "general (alt5)" => "ALT 5 (Syndata + Disorder)",
        "general (alt11)" => "ALT 11 (Усиленный для 4K YouTube)",
        "general (fake tls auto)" => "FAKE TLS AUTO (Адаптивный Fake TLS)",
        "general (simple fake)" => "SIMPLE FAKE (Легковесный HostFake)",
        "general (exp)" => "EXP (Экспериментальный)",
        _ => name.Replace("general", "General").Replace(".bat", "")
    };

    private static string GetDescription(string name)
    {
        if (name.Contains("ALT11", StringComparison.OrdinalIgnoreCase)) return "Оптимизирован для стабильного воспроизведения YouTube в высоком качестве (1080p/4K).";
        if (name.Contains("ALT2", StringComparison.OrdinalIgnoreCase) || name.Equals("general (ALT)", StringComparison.OrdinalIgnoreCase)) return "Сбалансированный пресет: Discord (RTC) + YouTube.";
        if (name.Contains("FAKE TLS AUTO", StringComparison.OrdinalIgnoreCase)) return "Автоматический выбор TLS ClientHello. Подходит при строгих DPI-блокировках.";
        if (name.Contains("SIMPLE FAKE", StringComparison.OrdinalIgnoreCase)) return "Упрощённая подделка пакетов без дополнительной фрагментации.";
        if (name.Contains("EXP", StringComparison.OrdinalIgnoreCase)) return "Экспериментальная стратегия с агрессивными параметрами десинхронизации.";
        if (name.Equals("general", StringComparison.OrdinalIgnoreCase)) return "Базовый универсальный конфиг (multisplit).";
        return "Альтернативная конфигурация параметров десинхронизации пакетов.";
    }

    private static string GetTag(string name)
    {
        if (name.Equals("general (ALT)", StringComparison.OrdinalIgnoreCase) || name.Equals("general (ALT2)", StringComparison.OrdinalIgnoreCase)) return "Хит";
        if (name.Contains("ALT11", StringComparison.OrdinalIgnoreCase)) return "YouTube 4K";
        if (name.Contains("FAKE TLS", StringComparison.OrdinalIgnoreCase)) return "Auto TLS";
        if (name.Contains("EXP", StringComparison.OrdinalIgnoreCase)) return "Тест";
        if (name.Contains("SIMPLE", StringComparison.OrdinalIgnoreCase)) return "Быстрый";
        if (name.Equals("general", StringComparison.OrdinalIgnoreCase)) return "Базовый";
        return "Пресет";
    }

    private static string GetTagColor(string name)
    {
        if (name.Equals("general (ALT)", StringComparison.OrdinalIgnoreCase) || name.Equals("general (ALT2)", StringComparison.OrdinalIgnoreCase)) return "#10B981";
        if (name.Contains("ALT11", StringComparison.OrdinalIgnoreCase)) return "#EC4899";
        if (name.Contains("FAKE TLS", StringComparison.OrdinalIgnoreCase)) return "#06B6D4";
        if (name.Contains("EXP", StringComparison.OrdinalIgnoreCase)) return "#EF4444";
        if (name.Contains("SIMPLE", StringComparison.OrdinalIgnoreCase)) return "#F59E0B";
        return "#3B82F6";
    }

    private static bool IsPopularPreset(string name) =>
        name.Equals("general (ALT)", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("general (ALT2)", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("general", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("general (ALT11)", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("general (FAKE TLS AUTO)", StringComparison.OrdinalIgnoreCase);
}
