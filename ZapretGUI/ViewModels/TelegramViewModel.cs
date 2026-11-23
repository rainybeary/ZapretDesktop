using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Threading;
using ZapretGUI.Models;
using ZapretGUI.Services;
using WpfApp = System.Windows.Application;
using WpfClipboard = System.Windows.Clipboard;

namespace ZapretGUI.ViewModels;

public class TelegramViewModel : INotifyPropertyChanged
{
    private static readonly Regex SafeDomainRegex = new(@"^(?:[a-zA-Z0-9](?:[a-zA-Z0-9\-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z]{2,63}$", RegexOptions.Compiled);

    private readonly TelegramProxyManager _manager;
    private readonly SettingsManager _settings;
    private readonly DispatcherTimer _uptimeTimer;
    private readonly object _logLock = new();
    private readonly Queue<string> _logBuffer = new();
    private readonly DispatcherTimer _logFlushTimer;
    private int _metricsTickCounter = 0;
    private string _cachedMemoryText = "0 MB";

    private TelegramProxyConfig? _runningSnapshot;
    private string _customCfDomain = string.Empty;
    private string _customCfWorkerDomain = string.Empty;
    private int _port = 1443;
    private bool _enableCfProxy = true;
    private bool _enableH2 = true;
    private bool _autoStartWithApp = false;
    private string _domainValidationMessage = string.Empty;
    private bool _isDomainValid = true;
    private string _workerDomainValidationMessage = string.Empty;
    private bool _isWorkerDomainValid = true;
    private string _portValidationMessage = string.Empty;
    private string _copyFeedbackMessage = string.Empty;
    private DispatcherTimer? _copyFeedbackTimer;
    private string _uptimeText = "00:00:00";
    private string _memoryText = "0 MB";

    public event PropertyChangedEventHandler? PropertyChanged;

    public TelegramProxyManager Manager => _manager;

    public TelegramProxyState State => _manager.State;

    public bool IsRunning => State == TelegramProxyState.Running;
    public bool IsStarting => State == TelegramProxyState.Starting;
    public bool IsStopped => State == TelegramProxyState.Stopped || State == TelegramProxyState.Error;

    public string StateText => State switch
    {
        TelegramProxyState.Running => "Работает",
        TelegramProxyState.Starting => "Запуск...",
        TelegramProxyState.Error => "Ошибка",
        _ => "Остановлен"
    };

    public string StatusText => StateText;

    public string StateBadgeColor => State switch
    {
        TelegramProxyState.Running => ZapretGUI.Theme.ThemeManager.StatusOnHex,
        TelegramProxyState.Starting => ZapretGUI.Theme.ThemeManager.StatusBusyHex,
        TelegramProxyState.Error => ZapretGUI.Theme.ThemeManager.StatusErrorHex,
        _ => ZapretGUI.Theme.ThemeManager.StatusOffHex
    };

    public void RefreshThemeColors() => OnPropertyChanged(nameof(StateBadgeColor));

    public string StateDescription => State switch
    {
        TelegramProxyState.Running => $"MTProto прокси активен на 127.0.0.1:{ActivePort}",
        TelegramProxyState.Starting => "Инициализация сетевого моста и проверка порта...",
        TelegramProxyState.Error => string.IsNullOrWhiteSpace(_manager.ErrorMessage)
            ? "Произошла ошибка при работе прокси"
            : _manager.ErrorMessage,
        _ => "Прокси отключен. Нажмите «Запустить прокси» для начала работы."
    };

    public string Secret => _settings.Current.TelegramProxy.Secret;

    public int Port
    {
        get => _port;
        set
        {
            if (SetField(ref _port, value))
            {
                ValidatePort();
                _settings.Current.TelegramProxy.Port = value;
                _settings.Save();
                NotifyRuntimeChanges();
            }
        }
    }

    public int ActivePort => (IsRunning && _runningSnapshot != null) ? _runningSnapshot.Port : Port;

    public string LocalAddressText => $"127.0.0.1:{ActivePort}";

    public bool HasPendingChanges => (IsRunning || IsStarting) &&
                                     _runningSnapshot != null &&
                                     !_settings.Current.TelegramProxy.RuntimeEquals(_runningSnapshot);

    public bool EnableCfProxy
    {
        get => _enableCfProxy;
        set
        {
            if (SetField(ref _enableCfProxy, value))
            {
                _settings.Current.TelegramProxy.EnableCfProxy = value;
                _settings.Save();
                NotifyRuntimeChanges();
            }
        }
    }

    public bool EnableH2
    {
        get => _enableH2;
        set
        {
            if (SetField(ref _enableH2, value))
            {
                _settings.Current.TelegramProxy.EnableH2 = value;
                _settings.Save();
                NotifyRuntimeChanges();
            }
        }
    }

    public string CustomCfDomain
    {
        get => _customCfDomain;
        set
        {
            if (SetField(ref _customCfDomain, value))
            {
                ValidateDomain();
                if (IsDomainValid)
                {
                    _settings.Current.TelegramProxy.CustomCfDomain = value.Trim();
                    _settings.Save();
                }
                NotifyRuntimeChanges();
            }
        }
    }

    public string CustomCfWorkerDomain
    {
        get => _customCfWorkerDomain;
        set
        {
            if (SetField(ref _customCfWorkerDomain, value))
            {
                ValidateWorkerDomain();
                if (IsWorkerDomainValid)
                {
                    _settings.Current.TelegramProxy.CustomCfWorkerDomain = value.Trim();
                    _settings.Save();
                }
                NotifyRuntimeChanges();
            }
        }
    }

    public bool AutoStartWithApp
    {
        get => _autoStartWithApp;
        set
        {
            if (SetField(ref _autoStartWithApp, value))
            {
                _settings.Current.TelegramProxy.AutoStartWithApp = value;
                _settings.Save();
            }
        }
    }

    public string ProxyUrl => $"tg://proxy?server=127.0.0.1&port={ActivePort}&secret=dd{Secret}";

    public string DomainValidationMessage
    {
        get => _domainValidationMessage;
        private set
        {
            if (SetField(ref _domainValidationMessage, value))
            {
                OnPropertyChanged(nameof(HasDomainValidationMessage));
            }
        }
    }

    public bool HasDomainValidationMessage => !string.IsNullOrWhiteSpace(DomainValidationMessage);

    public bool IsDomainValid
    {
        get => _isDomainValid;
        private set => SetField(ref _isDomainValid, value);
    }

    public string WorkerDomainValidationMessage
    {
        get => _workerDomainValidationMessage;
        private set
        {
            if (SetField(ref _workerDomainValidationMessage, value))
            {
                OnPropertyChanged(nameof(HasWorkerDomainValidationMessage));
            }
        }
    }

    public bool HasWorkerDomainValidationMessage => !string.IsNullOrWhiteSpace(WorkerDomainValidationMessage);

    public bool IsWorkerDomainValid
    {
        get => _isWorkerDomainValid;
        private set => SetField(ref _isWorkerDomainValid, value);
    }

    public string PortValidationMessage
    {
        get => _portValidationMessage;
        private set => SetField(ref _portValidationMessage, value);
    }

    public string CopyFeedbackMessage
    {
        get => _copyFeedbackMessage;
        private set
        {
            if (SetField(ref _copyFeedbackMessage, value))
            {
                OnPropertyChanged(nameof(HasCopyFeedback));
            }
        }
    }

    public bool HasCopyFeedback => !string.IsNullOrEmpty(CopyFeedbackMessage);

    public string UptimeText
    {
        get => _uptimeText;
        private set => SetField(ref _uptimeText, value);
    }

    public string MemoryText
    {
        get => _memoryText;
        private set => SetField(ref _memoryText, value);
    }

    public ObservableCollection<string> Logs { get; } = new();

    // Commands
    public RelayCommand TogglePowerCommand { get; }
    public RelayCommand RestartProxyCommand { get; }
    public RelayCommand OpenInTelegramCommand { get; }
    public RelayCommand CopyLinkCommand { get; }
    public RelayCommand CopyAddressCommand { get; }
    public RelayCommand ClearLogsCommand { get; }
    public RelayCommand OpenCfDocsCommand { get; }
    public RelayCommand OpenCfWorkerDocsCommand { get; }
    public RelayCommand OpenLicenseCommand { get; }
    public RelayCommand OpenGitHubCommand { get; }

    public TelegramViewModel(TelegramProxyManager manager, SettingsManager settings)
    {
        _manager = manager;
        _settings = settings;

        // Load persisted settings
        var cfg = _settings.Current.TelegramProxy;
        _port = cfg.Port > 0 ? cfg.Port : 1443;
        _enableCfProxy = cfg.EnableCfProxy;
        _enableH2 = cfg.EnableH2;
        _customCfDomain = cfg.CustomCfDomain ?? string.Empty;
        _customCfWorkerDomain = cfg.CustomCfWorkerDomain ?? string.Empty;
        _autoStartWithApp = cfg.AutoStartWithApp;

        ValidateDomain();
        ValidateWorkerDomain();
        ValidatePort();

        _manager.StateChanged += OnManagerStateChanged;
        _manager.LogMessage += OnManagerLogMessage;

        TogglePowerCommand = new RelayCommand(async () => await ToggleProxyAsync());
        RestartProxyCommand = new RelayCommand(async () => await RestartProxyAsync());
        OpenInTelegramCommand = new RelayCommand(OpenInTelegram);
        CopyLinkCommand = new RelayCommand(CopyLink);
        CopyAddressCommand = new RelayCommand(CopyAddress);
        ClearLogsCommand = new RelayCommand(ClearLogs);
        OpenCfDocsCommand = new RelayCommand(OpenCfDocs);
        OpenCfWorkerDocsCommand = new RelayCommand(OpenCfWorkerDocs);
        OpenLicenseCommand = new RelayCommand(OpenLicense);
        OpenGitHubCommand = new RelayCommand(() => OpenUrl("https://github.com/Flowseal/tg-ws-proxy"));

        _uptimeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uptimeTimer.Tick += (_, _) => UpdateMetrics();
        _uptimeTimer.Start();

        _logFlushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _logFlushTimer.Tick += (_, _) => FlushLogBuffer();
        _logFlushTimer.Start();
    }

    private void NotifyRuntimeChanges()
    {
        OnPropertyChanged(nameof(ActivePort));
        OnPropertyChanged(nameof(ProxyUrl));
        OnPropertyChanged(nameof(LocalAddressText));
        OnPropertyChanged(nameof(HasPendingChanges));
        OnPropertyChanged(nameof(StateDescription));
    }

    private void OnManagerStateChanged(TelegramProxyState state)
    {
        if (state == TelegramProxyState.Running)
        {
            _runningSnapshot = _manager.ActiveConfig?.Clone();
        }
        else if (state == TelegramProxyState.Stopped || state == TelegramProxyState.Error)
        {
            _runningSnapshot = null;
        }

        WpfApp.Current?.Dispatcher?.InvokeAsync(() =>
        {
            OnPropertyChanged(nameof(State));
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(IsStarting));
            OnPropertyChanged(nameof(IsStopped));
            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StateBadgeColor));
            NotifyRuntimeChanges();
        });
    }

    private void OnManagerLogMessage(string msg)
    {
        lock (_logLock)
        {
            _logBuffer.Enqueue(msg);
            while (_logBuffer.Count > 1000)
            {
                _logBuffer.Dequeue();
            }
        }
    }

    private void FlushLogBuffer()
    {
        List<string> batch;
        lock (_logLock)
        {
            if (_logBuffer.Count == 0) return;
            batch = new List<string>(_logBuffer.Count);
            while (_logBuffer.Count > 0)
            {
                batch.Add(_logBuffer.Dequeue());
            }
        }

        if (batch.Count == 0) return;

        for (int i = 0; i < batch.Count; i++)
        {
            Logs.Add(batch[i]);
        }

        while (Logs.Count > 1000)
        {
            Logs.RemoveAt(0);
        }
    }

    public async Task ToggleProxyAsync()
    {
        if (IsRunning || IsStarting)
        {
            await _manager.StopAsync();
        }
        else
        {
            if (!IsDomainValid || !IsWorkerDomainValid)
            {
                return;
            }

            ValidatePort();
            if (!string.IsNullOrEmpty(PortValidationMessage))
            {
                return;
            }

            var cfg = _settings.Current.TelegramProxy;
            cfg.Port = Port;
            cfg.EnableCfProxy = EnableCfProxy;
            cfg.EnableH2 = EnableH2;
            cfg.CustomCfDomain = CustomCfDomain.Trim();
            cfg.CustomCfWorkerDomain = CustomCfWorkerDomain.Trim();

            await _manager.StartAsync(cfg);
        }
    }

    public async Task RestartProxyAsync()
    {
        if (!IsDomainValid || !IsWorkerDomainValid)
        {
            return;
        }

        ValidatePort();
        if (!string.IsNullOrEmpty(PortValidationMessage))
        {
            return;
        }

        var cfg = _settings.Current.TelegramProxy;
        cfg.Port = Port;
        cfg.EnableCfProxy = EnableCfProxy;
        cfg.EnableH2 = EnableH2;
        cfg.CustomCfDomain = CustomCfDomain.Trim();
        cfg.CustomCfWorkerDomain = CustomCfWorkerDomain.Trim();
        _settings.Save();

        await _manager.StopAsync();
        await _manager.StartAsync(cfg);
    }

    private void OpenInTelegram()
    {
        try
        {
            string url = ProxyUrl;
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                (string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(uri.Scheme, "tg", StringComparison.OrdinalIgnoreCase)))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                });
                ShowCopyFeedback("Ссылка передана в Telegram!");
            }
            else
            {
                CopyLink();
                ShowCopyFeedback("Недопустимая ссылка. Скопирована в буфер!");
            }
        }
        catch (Exception ex)
        {
            CopyLink();
            ShowCopyFeedback($"Не удалось открыть напрямую ({ex.Message}). Ссылка скопирована в буфер!");
        }
    }

    private void CopyLink()
    {
        try
        {
            WpfClipboard.SetText(ProxyUrl);
            ShowCopyFeedback("✓ Ссылка скопирована в буфер обмена!");
        }
        catch (Exception ex)
        {
            ShowCopyFeedback($"Ошибка копирования: {ex.Message}");
        }
    }

    private void CopyAddress()
    {
        try
        {
            WpfClipboard.SetText(LocalAddressText);
            ShowCopyFeedback($"✓ Адрес {LocalAddressText} скопирован!");
        }
        catch (Exception ex)
        {
            ShowCopyFeedback($"Ошибка копирования: {ex.Message}");
        }
    }

    private void ShowCopyFeedback(string msg)
    {
        CopyFeedbackMessage = msg;
        _copyFeedbackTimer?.Stop();
        _copyFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _copyFeedbackTimer.Tick += (_, _) =>
        {
            _copyFeedbackTimer.Stop();
            CopyFeedbackMessage = string.Empty;
        };
        _copyFeedbackTimer.Start();
    }

    private void ClearLogs()
    {
        lock (_logLock)
        {
            _logBuffer.Clear();
        }
        Logs.Clear();
        _manager.ClearLogs();
    }

    private void ValidateDomain()
    {
        string raw = CustomCfDomain.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            IsDomainValid = true;
            DomainValidationMessage = string.Empty;
            return;
        }

        var parts = raw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var p in parts)
        {
            string d = p.Trim();
            if (d.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                d.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                d.Contains('/'))
            {
                IsDomainValid = false;
                DomainValidationMessage = "Укажите только домен (без http://, https:// и слэшей).";
                return;
            }

            if (!SafeDomainRegex.IsMatch(d))
            {
                IsDomainValid = false;
                DomainValidationMessage = $"Неверный формат домена: {d} (пример: cf.mydomain.com).";
                return;
            }
        }

        IsDomainValid = true;
        DomainValidationMessage = parts.Length > 1
            ? $"✓ Настроено доменов: {parts.Length}"
            : "✓ Корректный домен Cloudflare";
    }

    private void ValidateWorkerDomain()
    {
        string raw = CustomCfWorkerDomain.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            IsWorkerDomainValid = true;
            WorkerDomainValidationMessage = string.Empty;
            return;
        }

        var parts = raw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var p in parts)
        {
            string d = p.Trim();
            if (d.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                d.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                d.Contains('/'))
            {
                IsWorkerDomainValid = false;
                WorkerDomainValidationMessage = "Укажите только домен (без http://, https:// и слэшей).";
                return;
            }

            if (!SafeDomainRegex.IsMatch(d))
            {
                IsWorkerDomainValid = false;
                WorkerDomainValidationMessage = $"Неверный формат домена: {d} (пример: worker.example.workers.dev).";
                return;
            }
        }

        IsWorkerDomainValid = true;
        WorkerDomainValidationMessage = parts.Length > 1
            ? $"✓ Настроено воркеров: {parts.Length}"
            : "✓ Корректный домен Cloudflare Worker";
    }

    private void ValidatePort()
    {
        if (Port < 1 || Port > 65535)
        {
            PortValidationMessage = "Порт должен быть в диапазоне от 1 до 65535.";
            return;
        }

        if (!IsRunning && !IsStarting)
        {
            var listeners = ProcessOwnershipHelper.GetTcpListenersOnPort(Port);
            if (listeners.Count > 0)
            {
                PortValidationMessage = $"Внимание: порт {Port} сейчас занят другим процессом.";
                return;
            }
        }

        PortValidationMessage = string.Empty;
    }

    private void OpenCfDocs()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "tgproxy", "docs", "RU", "CfProxy.md"),
            Path.Combine(baseDir, "docs", "RU", "CfProxy.md"),
            Path.Combine(baseDir, "..", "tgproxy", "docs", "RU", "CfProxy.md")
        };

        try
        {
            var parent = Directory.GetParent(baseDir)?.FullName;
            if (parent != null)
            {
                candidates.Add(Path.Combine(parent, "tgproxy", "docs", "RU", "CfProxy.md"));
                candidates.Add(Path.Combine(parent, "ZapretGUI", "tgproxy", "docs", "RU", "CfProxy.md"));
            }
        }
        catch { }

        foreach (var doc in candidates)
        {
            try
            {
                if (File.Exists(doc))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{Path.GetFullPath(doc)}\"",
                        UseShellExecute = false
                    });
                    return;
                }
            }
            catch { }
        }

        OpenUrl("https://github.com/Flowseal/tg-ws-proxy/blob/main/docs/RU/CfProxy.md");
    }

    private void OpenCfWorkerDocs()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "tgproxy", "docs", "RU", "CfWorker.md"),
            Path.Combine(baseDir, "docs", "RU", "CfWorker.md"),
            Path.Combine(baseDir, "..", "tgproxy", "docs", "RU", "CfWorker.md")
        };

        try
        {
            var parent = Directory.GetParent(baseDir)?.FullName;
            if (parent != null)
            {
                candidates.Add(Path.Combine(parent, "tgproxy", "docs", "RU", "CfWorker.md"));
                candidates.Add(Path.Combine(parent, "ZapretGUI", "tgproxy", "docs", "RU", "CfWorker.md"));
            }
        }
        catch { }

        foreach (var doc in candidates)
        {
            try
            {
                if (File.Exists(doc))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{Path.GetFullPath(doc)}\"",
                        UseShellExecute = false
                    });
                    return;
                }
            }
            catch { }
        }

        OpenUrl("https://github.com/Flowseal/tg-ws-proxy/blob/main/docs/RU/CfWorker.md");
    }

    private void OpenLicense()
    {
        string licensePath = _manager.LocateLicenseFile();
        if (File.Exists(licensePath))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "notepad.exe",
                    Arguments = $"\"{licensePath}\"",
                    UseShellExecute = false
                });
                return;
            }
            catch { }
        }

        OpenUrl("https://github.com/Flowseal/tg-ws-proxy/blob/main/LICENSE");
    }

    private static void OpenUrl(string url)
    {
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                (string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(uri.Scheme, "tg", StringComparison.OrdinalIgnoreCase)))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                });
            }
        }
        catch { }
    }

    private void UpdateMetrics()
    {
        if (IsRunning)
        {
            var up = _manager.Uptime;
            UptimeText = $"{(int)up.TotalHours:00}:{up.Minutes:00}:{up.Seconds:00}";

            _metricsTickCounter++;
            if (_metricsTickCounter % 3 == 1 || _cachedMemoryText == "0 MB")
            {
                long mem = _manager.MemoryUsageBytes;
                _cachedMemoryText = $"{mem / (1024 * 1024)} MB";
            }
            MemoryText = _cachedMemoryText;
        }
        else
        {
            UptimeText = "00:00:00";
            MemoryText = "0 MB";
            _cachedMemoryText = "0 MB";
            _metricsTickCounter = 0;
        }
    }

    public void PauseTimers()
    {
        _uptimeTimer?.Stop();
        _logFlushTimer?.Stop();
    }

    public void ResumeTimers()
    {
        _uptimeTimer?.Start();
        _logFlushTimer?.Start();
    }

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
