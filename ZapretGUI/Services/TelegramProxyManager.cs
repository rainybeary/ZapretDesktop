using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ZapretGUI.Services;

public enum TelegramProxyState
{
    Stopped,
    Starting,
    Running,
    Error
}

public class TelegramProxyManager : IDisposable
{
    private static readonly Regex SafeDomainRegex = new(@"^(?:[a-zA-Z0-9](?:[a-zA-Z0-9\-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z]{2,63}$", RegexOptions.Compiled);

    private Process? _proxyProcess;
    private DateTime? _startTime;
    private TelegramProxyState _state = TelegramProxyState.Stopped;
    private string _errorMessage = string.Empty;
    private readonly ConcurrentQueue<string> _recentLogs = new();
    private const int MaxLogLines = 200;
    private CancellationTokenSource? _monitorCts;
    private CancellationTokenSource? _startCts;
    private CancellationTokenSource? _restartCts;
    private TelegramProxyConfig? _activeConfigSnapshot;
    private readonly List<DateTime> _crashTimestamps = new();
    private readonly object _crashLock = new();
    private volatile bool _isStopRequested;
    private readonly SemaphoreSlim _actionLock = new(1, 1);
    private bool _disposed;

    public event Action<string>? LogMessage;
    public event Action<TelegramProxyState>? StateChanged;

    public TelegramProxyState State
    {
        get => _state;
        private set
        {
            if (_state != value)
            {
                _state = value;
                StateChanged?.Invoke(_state);
            }
        }
    }

    public string ErrorMessage => _errorMessage;
    public TelegramProxyConfig? ActiveConfigSnapshot => _activeConfigSnapshot?.Clone();
    public TelegramProxyConfig? ActiveConfig => ActiveConfigSnapshot;
    public int? ProcessId
    {
        get
        {
            var p = _proxyProcess;
            if (p == null) return null;
            try
            {
                return p.HasExited ? null : p.Id;
            }
            catch
            {
                return null;
            }
        }
    }
    public TimeSpan Uptime => (_startTime != null && State == TelegramProxyState.Running) ? DateTime.Now - _startTime.Value : TimeSpan.Zero;
    public IReadOnlyList<string> RecentLogs => _recentLogs.ToArray();

    public long MemoryUsageBytes
    {
        get
        {
            try
            {
                if (_proxyProcess != null && !_proxyProcess.HasExited)
                {
                    _proxyProcess.Refresh();
                    return _proxyProcess.WorkingSet64;
                }
            }
            catch { }
            return 0;
        }
    }

    public string LocateProxyExecutable()
    {
        string runtimeProxy = Path.Combine(PayloadExtractor.TgProxyRuntimePath, "tg_ws_proxy.exe");
        if (File.Exists(runtimeProxy)) return runtimeProxy;

#if DEBUG
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "tgproxy", "tg_ws_proxy.exe"),
            Path.Combine(baseDir, "..", "tgproxy", "tg_ws_proxy.exe"),
            Path.Combine(baseDir, "..", "..", "..", "tgproxy", "tg_ws_proxy.exe"),
            Path.Combine(baseDir, "..", "..", "..", "..", "tgproxy", "tg_ws_proxy.exe")
        };
        foreach (var c in candidates)
        {
            try
            {
                string full = Path.GetFullPath(c);
                if (File.Exists(full)) return full;
            }
            catch { }
        }
#endif
        return runtimeProxy;
    }

    public string LocateLicenseFile()
    {
        string dir = Path.GetDirectoryName(LocateProxyExecutable()) ?? "";
        string license = Path.Combine(dir, "LICENSE");
        if (File.Exists(license)) return license;
        return Path.Combine(PayloadExtractor.TgProxyRuntimePath, "LICENSE");
    }

    public static bool IsPortInUse(int port) => ProcessOwnershipHelper.GetTcpListenersOnPort(port).Count > 0;

    public static bool IsProcessListeningOnPort(int pid, int port)
    {
        var listeners = ProcessOwnershipHelper.GetTcpListenersOnPort(port);
        if (listeners.Count == 0) return false;

        foreach (var l in listeners)
        {
            if (!ProcessOwnershipHelper.IsLoopbackOrAny(l.LocalAddress))
                continue;

            if (l.Pid == pid) return true;

            try
            {
                using var p = Process.GetProcessById(l.Pid);
                if (string.Equals(p.ProcessName, "tg_ws_proxy", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
        }

        return false;
    }

    public async Task<bool> StartAsync(TelegramProxyConfig config)
    {
        var snapshot = config.Clone();

        await _actionLock.WaitAsync();
        try
        {
            if (_disposed) return false;
            if (_proxyProcess != null && !_proxyProcess.HasExited && (State == TelegramProxyState.Running || State == TelegramProxyState.Starting))
                return true;

            _isStopRequested = false;
            _startCts?.Cancel();
            _startCts?.Dispose();
            _startCts = new CancellationTokenSource();
            var startToken = _startCts.Token;

            string exePath = LocateProxyExecutable();
            if (ProcessOwnershipHelper.PathsEqual(Path.GetDirectoryName(exePath), PayloadExtractor.TgProxyRuntimePath))
            {
                if (!PayloadExtractor.VerifyFileAgainstPayload(exePath, "payload.tgproxy.zip", "tg_ws_proxy.exe", out var verifyErr))
                {
                    AppendLog($"[!] {verifyErr} Восстановление из пакета...");
                    PayloadExtractor.RepairPayload("tgproxy", "payload.tgproxy.zip", PayloadExtractor.TgProxyRuntimePath);
                    if (!PayloadExtractor.VerifyFileAgainstPayload(exePath, "payload.tgproxy.zip", "tg_ws_proxy.exe", out verifyErr))
                    {
                        _errorMessage = verifyErr ?? "Ошибка проверки целостности tg_ws_proxy.exe.";
                        AppendLog($"[X] {_errorMessage}");
                        State = TelegramProxyState.Error;
                        return false;
                    }
                }
            }

            if (!File.Exists(exePath))
            {
                _errorMessage = $"Файл tg_ws_proxy.exe не найден: {exePath}";
                AppendLog($"[X] {_errorMessage}");
                State = TelegramProxyState.Error;
                return false;
            }

            await StopInternalAsync();
            if (_isStopRequested || startToken.IsCancellationRequested || _disposed)
            {
                State = TelegramProxyState.Stopped;
                return false;
            }

            // Ждём освобождения порта до 3 секунд, затем проверяем точного владельца по PID
            var listeners = ProcessOwnershipHelper.GetTcpListenersOnPort(snapshot.Port);
            for (int i = 0; i < 20 && listeners.Count > 0; i++)
            {
                await Task.Delay(150, startToken);
                listeners = ProcessOwnershipHelper.GetTcpListenersOnPort(snapshot.Port);
            }

            if (listeners.Count > 0)
            {
                bool killedOwnedStale = false;
                foreach (var (pid, _) in listeners)
                {
                    string? ownerPath = ProcessOwnershipHelper.GetProcessExecutablePath(pid);
                    if (ProcessOwnershipHelper.PathsEqual(ownerPath, exePath))
                    {
                        try
                        {
                            using var p = Process.GetProcessById(pid);
                            AppendLog($"[!] Завершаем зависший экземпляр нашего прокси (PID: {pid}) на порту {snapshot.Port}...");
                            p.Kill(entireProcessTree: true);
                            p.WaitForExit(1000);
                            killedOwnedStale = true;
                        }
                        catch { }
                    }
                    else
                    {
                        string procLabel = !string.IsNullOrEmpty(ownerPath) ? Path.GetFileName(ownerPath) : $"PID {pid}";
                        _errorMessage = $"Порт {snapshot.Port} занят другим процессом ({procLabel}, PID: {pid}). Выберите другой порт.";
                        AppendLog($"[!] {_errorMessage}");
                        State = TelegramProxyState.Error;
                        return false;
                    }
                }

                if (killedOwnedStale)
                {
                    await Task.Delay(400, startToken);
                    if (IsPortInUse(snapshot.Port))
                    {
                        _errorMessage = $"Порт {snapshot.Port} всё ещё занят после завершения старого процесса.";
                        AppendLog($"[!] {_errorMessage}");
                        State = TelegramProxyState.Error;
                        return false;
                    }
                }
            }

            State = TelegramProxyState.Starting;
            AppendLog($"[▶] Запуск tg-ws-proxy v1.11.4 на порту {snapshot.Port}...");

            string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZapretGUI");
            Directory.CreateDirectory(logDir);
            string logFile = Path.Combine(logDir, "tgproxy.log");

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath),
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("--host"); psi.ArgumentList.Add("127.0.0.1");
            psi.ArgumentList.Add("--port"); psi.ArgumentList.Add(snapshot.Port.ToString());
            psi.ArgumentList.Add("--secret"); psi.ArgumentList.Add(snapshot.Secret.Trim());
            psi.ArgumentList.Add("--log-file"); psi.ArgumentList.Add(logFile);
            if (!snapshot.EnableCfProxy) psi.ArgumentList.Add("--no-cfproxy");
            if (!snapshot.EnableH2) psi.ArgumentList.Add("--no-h2");

            foreach (var d in ExtractValidDomains(snapshot.CustomCfDomain))
            {
                psi.ArgumentList.Add("--cfproxy-domain");
                psi.ArgumentList.Add(d);
            }
            foreach (var wd in ExtractValidDomains(snapshot.CustomCfWorkerDomain))
            {
                psi.ArgumentList.Add("--cfproxy-worker-domain");
                psi.ArgumentList.Add(wd);
            }

            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            psi.Environment["PYTHONUTF8"] = "1";
            psi.Environment["PYTHONUNBUFFERED"] = "1";

            var proc = new Process { StartInfo = psi };
            proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) AppendLog($"[tgproxy] {e.Data}"); };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                string tag = e.Data.Contains("ERROR", StringComparison.OrdinalIgnoreCase) || e.Data.Contains("CRITICAL", StringComparison.OrdinalIgnoreCase)
                    ? "[tgproxy:err]" : "[tgproxy]";
                AppendLog($"{tag} {e.Data}");
            };

            if (!proc.Start())
            {
                proc.Dispose();
                _errorMessage = "Не удалось запустить процесс tg_ws_proxy.exe.";
                AppendLog($"[X] {_errorMessage}");
                State = TelegramProxyState.Error;
                return false;
            }

            _proxyProcess = proc;
            _activeConfigSnapshot = snapshot;
            JobObjectService.Instance.AssignProcess(proc);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            bool portOpened = false;
            for (int i = 0; i < 40; i++)
            {
                if (_isStopRequested || startToken.IsCancellationRequested || _disposed) return false;
                await Task.Delay(200, startToken);

                if (proc.HasExited)
                {
                    if (_isStopRequested || startToken.IsCancellationRequested)
                    {
                        State = TelegramProxyState.Stopped;
                        return false;
                    }
                    int exitCode = -1;
                    try { exitCode = proc.ExitCode; } catch { }
                    _errorMessage = $"Прокси завершился с кодом {exitCode}. Проверьте журнал.";
                    AppendLog($"[X] {_errorMessage}");
                    TriggerAutoRestart(exitCode);
                    return false;
                }

                if (IsProcessListeningOnPort(proc.Id, snapshot.Port))
                {
                    portOpened = true;
                    break;
                }
            }

            if (_isStopRequested || startToken.IsCancellationRequested || _disposed) return false;

            if (portOpened)
            {
                _startTime = DateTime.Now;
                State = TelegramProxyState.Running;
                AppendLog($"[✓] Telegram-прокси запущен (PID: {proc.Id}, порт: {snapshot.Port}).");
            }
            else
            {
                State = TelegramProxyState.Starting;
                AppendLog("[!] Ожидание открытия сокета нашим процессом...");
            }

            if (!_isStopRequested && !_disposed && !proc.HasExited)
            {
                StartHealthMonitor(proc, snapshot.Port);
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (_isStopRequested) return false;
            _errorMessage = $"Ошибка запуска: {ex.Message}";
            AppendLog($"[X] {_errorMessage}");
            State = TelegramProxyState.Error;
            return false;
        }
        finally
        {
            _actionLock.Release();
        }
    }

    public async Task StopAsync()
    {
        _isStopRequested = true;
        _restartCts?.Cancel();
        _restartCts?.Dispose();
        _restartCts = null;

        lock (_crashLock) _crashTimestamps.Clear();
        try { _startCts?.Cancel(); } catch { }

        await _actionLock.WaitAsync();
        try { await StopInternalAsync(); }
        finally { _actionLock.Release(); }
    }

    private async Task StopInternalAsync()
    {
        StopHealthMonitor();

        if (_proxyProcess != null)
        {
            try
            {
                if (!_proxyProcess.HasExited)
                {
                    _proxyProcess.Kill(entireProcessTree: true);
                    await Task.Run(() => { try { _proxyProcess.WaitForExit(1000); } catch { } });
                }
            }
            catch { }
            finally
            {
                try { _proxyProcess.Dispose(); } catch { }
                _proxyProcess = null;
            }
        }

        _startTime = null;
        _activeConfigSnapshot = null;
        State = TelegramProxyState.Stopped;
        AppendLog("[■] Telegram-прокси остановлен.");
    }

    private void TriggerAutoRestart(int exitCode)
    {
        var snapshot = _activeConfigSnapshot?.Clone();
        if (_isStopRequested || _disposed || snapshot == null)
        {
            State = TelegramProxyState.Stopped;
            return;
        }

        var now = DateTime.Now;
        int crashCount;
        lock (_crashLock)
        {
            _crashTimestamps.RemoveAll(t => (now - t).TotalMinutes > 2);
            _crashTimestamps.Add(now);
            crashCount = _crashTimestamps.Count;
        }

        if (crashCount >= 3)
        {
            _errorMessage = "Прокси постоянно падает, см. журнал.";
            AppendLog($"[X] {_errorMessage}");
            State = TelegramProxyState.Error;
            return;
        }

        int delaySeconds = crashCount == 1 ? 1 : 3;
        AppendLog($"[!] Прокси упал (код {exitCode}), перезапуск через {delaySeconds} с...");
        State = TelegramProxyState.Starting;

        _restartCts?.Cancel();
        _restartCts?.Dispose();
        _restartCts = new CancellationTokenSource();
        var token = _restartCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delaySeconds * 1000, token);
                if (_isStopRequested || _disposed || token.IsCancellationRequested) return;
                await StartAsync(snapshot);
            }
            catch { }
        }, token);
    }

    private void StartHealthMonitor(Process proc, int port)
    {
        StopHealthMonitor();
        _monitorCts = new CancellationTokenSource();
        var token = _monitorCts.Token;

        _ = Task.Run(async () =>
        {
            int failCount = 0;
            bool warned = false;
            var startedAt = DateTime.Now;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(2000, token);
                    if (_disposed || _isStopRequested) break;

                    if (proc.HasExited)
                    {
                        int code = -1;
                        try { code = proc.ExitCode; } catch { }
                        TriggerAutoRestart(code);
                        break;
                    }

                    if (IsProcessListeningOnPort(proc.Id, port))
                    {
                        failCount = 0;
                        warned = false;
                        if (State != TelegramProxyState.Running)
                        {
                            _startTime ??= DateTime.Now;
                            State = TelegramProxyState.Running;
                        }
                    }
                    else
                    {
                        failCount++;
                        if (!warned)
                        {
                            warned = true;
                            AppendLog("[!] Ожидание ответа сокета прокси...");
                        }
                        if (failCount >= 3 && (DateTime.Now - startedAt).TotalSeconds > 15 && State != TelegramProxyState.Error)
                        {
                            _errorMessage = $"Процесс (PID {proc.Id}) не слушает порт {port}.";
                            AppendLog($"[!] {_errorMessage}");
                            State = TelegramProxyState.Error;
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch { }
            }
        }, token);
    }

    private void StopHealthMonitor()
    {
        try { _monitorCts?.Cancel(); _monitorCts?.Dispose(); } catch { }
        finally { _monitorCts = null; }
    }

    private static IEnumerable<string> ExtractValidDomains(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) yield break;
        foreach (var part in raw.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = part.Trim();
            if (SafeDomainRegex.IsMatch(trimmed)) yield return trimmed;
        }
    }

    private void AppendLog(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _recentLogs.Enqueue(line);
        while (_recentLogs.Count > MaxLogLines) _recentLogs.TryDequeue(out _);
        LogMessage?.Invoke(line);
    }

    public void ClearLogs() { while (_recentLogs.TryDequeue(out _)) { } }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _isStopRequested = true;
        try { _startCts?.Cancel(); _startCts?.Dispose(); } catch { }
        try { _restartCts?.Cancel(); _restartCts?.Dispose(); } catch { }
        StopHealthMonitor();
        try
        {
            if (_proxyProcess != null && !_proxyProcess.HasExited)
            {
                _proxyProcess.Kill(entireProcessTree: true);
                _proxyProcess.Dispose();
            }
        }
        catch { }
        try { _actionLock.Dispose(); } catch { }
        GC.SuppressFinalize(this);
    }
}
