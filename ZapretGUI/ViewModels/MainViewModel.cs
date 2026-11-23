using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using ZapretGUI.Models;
using ZapretGUI.Services;
using WpfApp = System.Windows.Application;

namespace ZapretGUI.ViewModels;

public enum ProtectionState
{
    Disconnected,
    Connecting,
    Connected,
    PausedByVpn,
    Error
}

public class MainViewModel : INotifyPropertyChanged
{
    private readonly ZapretManager _manager;
    private readonly DiagnosticService _diagnostics;
    private readonly ListManager _listManager;
    private readonly SettingsManager _settings;
    private readonly ZapretToolsService _tools;
    private readonly TelegramProxyManager _telegramProxyManager;
    private readonly DispatcherTimer _uptimeTimer;
    private readonly object _logLock = new();
    private readonly System.Collections.Generic.Queue<string> _logBuffer = new();
    private CancellationTokenSource? _powerCts;
    private Task? _benchmarkTask;
    private Task? _testTask;
    private bool _benchmarkSkipRestoreOnCancel;
    private bool _isBenchmarkPaused;
    private bool _isTestingUserDomains;
    private string _userDomainTestStatus = string.Empty;
    private CancellationTokenSource? _userDomainTestCts;
    private readonly DispatcherTimer _logFlushTimer;
    private int _metricsTickCounter = 0;
    private string _cachedMemoryStr = "0 MB";
    private readonly VpnWatcherService _vpnWatcher = new();
    private bool _wasRunningBeforeVpn = false;
    private string _activeVpnName = string.Empty;
    private CancellationTokenSource? _testCts;

    public TelegramViewModel Telegram { get; }

    // View Navigation
    private string _currentView = "Home";
    private string _searchPresetText = string.Empty;
    private string _selectedFilterCategory = "Все";

    // UI state
    private ZapretConfig? _selectedConfig;
    private bool _isBusy = false;
    private bool _isTesting = false;
    private bool _isBenchmarking = false;
    private string _benchmarkProgressText = string.Empty;
    private double _benchmarkProgressValue = 0;
    private BenchmarkResult? _topRecommendedResult;
    private CancellationTokenSource? _benchmarkCts;
    private string _appsSubTab = "Diagnostics";
    private string _uptimeText = "00:00:00";
    private string _memoryText = "0 MB";
    private string _pingSummaryText = "32 ms";
    private string _selectedListFile = "list-general-user.txt";
    private string _currentlyLoadedListFile = "list-general-user.txt";
    private string _originalListText = string.Empty;
    private string _listEditorText = string.Empty;
    private string _newDomainInput = string.Empty;
    private string _errorMessage = string.Empty;

    // Game Filter State
    private string _gameFilterMode = "disabled";
    private string _gameFilterStatus = "disabled";
    private string _gameFilterTcpRange = "1024-65535";
    private string _gameFilterUdpRange = "1024-65535";

    // IPSet Filter State
    private string _ipsetStatus = "loaded";
    private bool _isIpsetUpdating = false;

    // Active Fakes State
    private string _currentDiscordFake = "(не найден)";
    private string _currentGameFake = "(не найден)";
    private string? _selectedDiscordFake;
    private string? _selectedGameFake;

    // Auto-Update State
    private bool _autoUpdateCheckEnabled = false;
    private bool _isCheckingUpdates = false;
    private string _updateStatusMessage = string.Empty;

    // App Self-Update (GitHub Releases)
    private readonly AppUpdateService _appUpdateService = new();
    private CancellationTokenSource? _appUpdateCts;
    private const string AppUpdateGitHubOwner = "rainybeary";
    private const string AppUpdateGitHubRepo = "ZapretDesktop";

    private bool _isCheckingAppUpdate;
    private bool _isAppUpdateDownloading;
    private double _appUpdateProgressPercent;
    private bool _hasAppUpdate;
    private string _latestAppVersion = string.Empty;
    private string _appUpdateChangelog = string.Empty;
    private string _appUpdateDownloadUrl = string.Empty;
    private string _appUpdateStatusMessage = "Установлена актуальная версия или проверка ещё не выполнялась.";
    private string _appUpdatePublishedDate = string.Empty;

    // Maintenance State
    private string _maintenanceStatusMessage = string.Empty;

    public ZapretManager Manager => _manager;
    public SettingsManager Settings => _settings;
    public ZapretToolsService Tools => _tools;

    // Navigation Properties
    public string CurrentView
    {
        get => _currentView;
        set
        {
            if (SetField(ref _currentView, value))
            {
                OnPropertyChanged(nameof(IsHomeView));
                OnPropertyChanged(nameof(IsZapretView));
                OnPropertyChanged(nameof(IsServersView));
                OnPropertyChanged(nameof(IsGamesView));
                OnPropertyChanged(nameof(IsDiagnosticsView));
                OnPropertyChanged(nameof(IsAppsView));
                OnPropertyChanged(nameof(IsListsView));
                OnPropertyChanged(nameof(IsSettingsView));
                OnPropertyChanged(nameof(IsLogsView));
                OnPropertyChanged(nameof(IsTelegramView));
                OnPropertyChanged(nameof(IsZapretSectionActive));
                OnPropertyChanged(nameof(ViewTitle));
            }
        }
    }

    public bool IsHomeView => CurrentView == "Home";
    public bool IsZapretView => CurrentView == "Zapret";
    public bool IsZapretSectionActive => IsZapretView || IsListsView || IsGamesView;
    public bool IsServersView => CurrentView == "Servers" || CurrentView == "Presets";
    public bool IsGamesView => CurrentView == "Games" || CurrentView == "GameFilter";
    public bool IsDiagnosticsView => CurrentView == "Diagnostics" || CurrentView == "Test" || CurrentView == "Benchmark";
    public bool IsAppsView => CurrentView == "Apps";
    public bool IsListsView => CurrentView == "Lists";
    public bool IsSettingsView => CurrentView == "Settings";
    public bool IsLogsView => CurrentView == "Logs";
    public bool IsTelegramView => CurrentView == "Telegram";

    public NetworkInfo NetworkInfo { get; } = new();

    public string AppsSubTab
    {
        get => _appsSubTab;
        set
        {
            if (SetField(ref _appsSubTab, value))
            {
                OnPropertyChanged(nameof(IsAppsDiagnosticsTab));
                OnPropertyChanged(nameof(IsAppsListsTab));
            }
        }
    }

    public bool IsAppsDiagnosticsTab => AppsSubTab == "Diagnostics";
    public bool IsAppsListsTab => AppsSubTab == "Lists";

    public BenchmarkResult? TopRecommendedResult
    {
        get => _topRecommendedResult;
        set
        {
            if (SetField(ref _topRecommendedResult, value))
            {
                OnPropertyChanged(nameof(HasTopRecommendation));
            }
        }
    }

    public double BenchmarkProgressValue
    {
        get => _benchmarkProgressValue;
        set => SetField(ref _benchmarkProgressValue, value);
    }

    public bool HasBenchmarkProgress => !string.IsNullOrWhiteSpace(BenchmarkProgressText);
    public bool HasTopRecommendation => TopRecommendedResult != null;
    public bool HasBenchmarkResults => BenchmarkResults.Count > 0;
    public bool HasNoBenchmarkResults => BenchmarkResults.Count == 0;

    public string ViewTitle => CurrentView switch
    {
        "Presets" => "Выбор стратегии (Пресеты)",
        "Diagnostics" => "Диагностика и бенчмарк",
        "GameFilter" => "Игровой фильтр портов",
        "Settings" => "Настройки",
        "Lists" => "Списки сайтов",
        "Logs" => "Журнал событий",
        "Telegram" => "Telegram Прокси",
        _ => "ZapretDesktop"
    };

    public string SearchPresetText
    {
        get => _searchPresetText;
        set
        {
            if (SetField(ref _searchPresetText, value))
            {
                ApplyConfigFilter();
            }
        }
    }

    public string SelectedFilterCategory
    {
        get => _selectedFilterCategory;
        set
        {
            if (SetField(ref _selectedFilterCategory, value))
            {
                ApplyConfigFilter();
            }
        }
    }

    public ObservableCollection<ZapretConfig> Configs { get; } = new();
    public ObservableCollection<ZapretConfig> FilteredConfigs { get; } = new();
    public ObservableCollection<TestTarget> TestTargets { get; } = new();
    public ObservableCollection<BenchmarkResult> BenchmarkResults { get; } = new();
    public ObservableCollection<string> Logs { get; } = new();
    public ObservableCollection<string> AvailableFakes { get; } = new();
    public ObservableCollection<string> DetectedConflicts { get; } = new();

    public ZapretConfig? SelectedConfig
    {
        get => _selectedConfig;
        set
        {
            if (SetField(ref _selectedConfig, value))
            {
                if (value != null)
                {
                    _settings.Current.SelectedConfigId = value.Id;
                    _settings.Save();
                }
            }
        }
    }

    private ProtectionState _protectionState = ProtectionState.Disconnected;
    public ProtectionState ProtectionState
    {
        get => _protectionState;
        private set
        {
            if (SetField(ref _protectionState, value))
            {
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(IsConnecting));
                OnPropertyChanged(nameof(IsConnected));
                OnPropertyChanged(nameof(IsDisconnected));
                OnPropertyChanged(nameof(IsError));
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusDescription));
                OnPropertyChanged(nameof(StatusColor));
                OnPropertyChanged(nameof(StatusGlowColor));
                OnPropertyChanged(nameof(AmbientColor));
                OnPropertyChanged(nameof(AmbientIntensity));
                OnPropertyChanged(nameof(SceneMode));
                OnPropertyChanged(nameof(PowerActionText));
                OnPropertyChanged(nameof(PowerButtonText));
                OnPropertyChanged(nameof(OverallStatusTitle));
                OnPropertyChanged(nameof(OverallStatusDescription));
                OnPropertyChanged(nameof(UptimeDisplay));
                OnPropertyChanged(nameof(MemoryDisplay));
                OnPropertyChanged(nameof(PingDisplay));
                OnPropertyChanged(nameof(WaveOpacity));
            }
        }
    }

    public bool IsRunning => ProtectionState == ProtectionState.Connected;
    public bool IsConnecting => ProtectionState == ProtectionState.Connecting;
    public bool IsConnected => ProtectionState == ProtectionState.Connected;
    public bool IsDisconnected => ProtectionState == ProtectionState.Disconnected;
    public bool IsError => ProtectionState == ProtectionState.Error;

    public string StatusText => ProtectionState switch
    {
        ProtectionState.Connected => "Работает",
        ProtectionState.Connecting => "Запускается...",
        ProtectionState.PausedByVpn => "Пауза (VPN)",
        ProtectionState.Error => "Ошибка",
        _ => "Отключен"
    };

    public string StatusDescription => ProtectionState switch
    {
        ProtectionState.Connected => "Обходит блокировки и возвращает доступ к нужным ресурсам.",
        ProtectionState.Connecting => "Инициализация фильтрации пакетов...",
        ProtectionState.PausedByVpn => $"Временно приостановлен, пока работает {_activeVpnName}, чтобы избежать ошибок ERR_QUIC.",
        ProtectionState.Error => !string.IsNullOrEmpty(_errorMessage) ? _errorMessage : "Не удалось запустить обход",
        _ => "Обход отключен. Включите переключатель для начала работы."
    };

    public string StatusColor => ProtectionState switch
    {
        ProtectionState.Connected => ZapretGUI.Theme.ThemeManager.StatusOnHex,
        ProtectionState.Connecting => ZapretGUI.Theme.ThemeManager.StatusBusyHex,
        ProtectionState.PausedByVpn => ZapretGUI.Theme.ThemeManager.StatusPausedHex,
        ProtectionState.Error => ZapretGUI.Theme.ThemeManager.StatusErrorHex,
        _ => ZapretGUI.Theme.ThemeManager.StatusOffHex
    };

    /// <summary>Режим фоновой сцены: On / Busy / Paused / Error / Off.</summary>
    public string SceneMode => ProtectionState switch
    {
        ProtectionState.Connected => "On",
        ProtectionState.Connecting => "Busy",
        ProtectionState.PausedByVpn => "Paused",
        ProtectionState.Error => "Error",
        _ => "Off"
    };

    public string PowerActionText => ProtectionState switch
    {
        ProtectionState.Connected => "Выключить",
        ProtectionState.Connecting => "Отмена",
        ProtectionState.PausedByVpn => "Пауза",
        ProtectionState.Error => "Повторить",
        _ => "Включить"
    };

    public string OverallStatusTitle => (IsRunning && Telegram.IsRunning)
        ? "Всё работает нормально"
        : IsRunning
            ? "Zapret активен"
            : Telegram.IsRunning
                ? "Telegram Proxy активен"
                : (ProtectionState == ProtectionState.PausedByVpn ? $"Пауза ({_activeVpnName})" : "Службы приостановлены");

    public string OverallStatusDescription => (IsRunning && Telegram.IsRunning)
        ? "Zapret и Telegram Proxy запущены. Доступ к ресурсам восстановлен."
        : IsRunning
            ? "Zapret запущен. Доступ к нужным ресурсам восстановлен."
            : Telegram.IsRunning
                ? "Telegram Proxy запущен. Трафик Telegram защищен."
                : (ProtectionState == ProtectionState.PausedByVpn ? $"Zapret на паузе из-за активного {(_activeVpnName.Length > 0 ? _activeVpnName : "VPN")}" : "Включите Zapret или Telegram Proxy для восстановления доступа.");

    public string StatusGlowColor => StatusColor;

    public string PowerButtonText => ProtectionState switch
    {
        ProtectionState.Connected => "ОТКЛЮЧИТЬ",
        ProtectionState.Connecting => "ОТМЕНА",
        ProtectionState.PausedByVpn => "ПАУЗА",
        ProtectionState.Error => "ПОВТОРИТЬ",
        _ => "ВКЛЮЧИТЬ"
    };

    public string UptimeDisplay => (IsConnected || _manager.IsRunning) ? UptimeText : "—";
    public string MemoryDisplay => (IsConnected || _manager.IsRunning) ? MemoryText : "—";
    public string PingDisplay => (IsConnected || _manager.IsRunning) ? PingSummaryText : "—";

    #region Appearance & Customization Properties

    public event Action<System.Windows.Media.Color>? TitleBarColorChanged;

    private static byte ClampByte(double val) => (byte)Math.Clamp((int)Math.Round(val), 0, 255);

    private static bool TryParseHexColor(string hex, out System.Windows.Media.Color color)
    {
        color = System.Windows.Media.Colors.Transparent;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        try
        {
            var res = System.Windows.Media.ColorConverter.ConvertFromString(hex.Trim());
            if (res is System.Windows.Media.Color c)
            {
                color = c;
                return true;
            }
        }
        catch { }
        return false;
    }

    // --- PRESETS & RECENT COLORS ---
    public ObservableCollection<string> RecentColors { get; } = new();

    public List<string> ThemePresetColors { get; } = new()
    {
        "#070B14", "#000000", "#0A1128", "#0F172A", "#120A24", "#061510", "#18090E", "#180C07"
    };

    public List<string> WavePresetColors { get; } = new()
    {
        "#00D2FF", "#10B981", "#C084FC", "#FB923C", "#F87171", "#38BDF8", "#FFFFFF"
    };

    public List<string> AccentPresetColors { get; } = new()
    {
        "#38BDF8", "#10B981", "#A855F7", "#F97316", "#EF4444", "#F59E0B", "#F1F5F9"
    };

    private DispatcherTimer? _themeDebounceTimer;
    private DispatcherTimer? _waveDebounceTimer;
    private DispatcherTimer? _accentDebounceTimer;

    // --- 1. GLOBAL APP THEME (Background, Titlebar, Sidebar, Cards) ---
    private System.Windows.Media.Color _appThemeColor = System.Windows.Media.Color.FromRgb(0x0B, 0x0C, 0x10);
    private string _appThemeColorHex = "#0B0C10";

    private string _uiTheme = "Light";
    public string UiTheme
    {
        get => _uiTheme;
        set
        {
            string normalized = value == "Dark" ? "Dark" : "Light";
            if (_uiTheme == normalized) return;
            _uiTheme = normalized;
            _settings.Current.UiTheme = normalized;
            _settings.Save();
            ApplyUiThemeResources();

            if (normalized == "Light")
                AppThemeColorHex = "#EAF2FB";
            else
                AppThemeColorHex = "#0B0C10";

            OnPropertyChanged();
            OnPropertyChanged(nameof(IsLightTheme));
            OnPropertyChanged(nameof(IsDarkTheme));
            OnPropertyChanged(nameof(ThemeToggleText));
            TitleBarColorChanged?.Invoke(ZapretGUI.Theme.ThemeManager.WindowColor);
        }
    }
    public bool IsLightTheme => UiTheme == "Light";
    public bool IsDarkTheme => UiTheme == "Dark";
    public string ThemeToggleText => IsLightTheme ? "Тёмная тема" : "Светлая тема";
    public RelayCommand ToggleUiThemeCommand { get; private set; } = null!;
    public RelayCommand SetUiThemeCommand { get; private set; } = null!;

    private void ApplyUiThemeResources()
    {
        var r = WpfApp.Current?.Resources;
        if (r == null) return;
        ZapretGUI.Theme.ThemeManager.Apply(UiTheme == "Dark", UiAccent);
        ZapretGUI.Controls.CardSpotlight.GloballyEnabled = EnableCardGlow;

        _windowBackgroundBrush = (SolidColorBrush)r["Brush.Background"];
        _surfaceCardBrush = (SolidColorBrush)r["Brush.SurfaceCard"];
        _subCardBackgroundBrush = (SolidColorBrush)r["Brush.SubCard"];
        _surfaceCardBorderBrush = (SolidColorBrush)r["Brush.Border"];
        _sidebarBackgroundBrush = (SolidColorBrush)r["Brush.Sidebar"];

        OnPropertyChanged(nameof(WindowBackgroundBrush));
        OnPropertyChanged(nameof(SurfaceCardBrush));
        OnPropertyChanged(nameof(SubCardBackgroundBrush));
        OnPropertyChanged(nameof(SurfaceCardBorderBrush));
        OnPropertyChanged(nameof(SidebarBackgroundBrush));
        OnPropertyChanged(nameof(StatusColor));
        OnPropertyChanged(nameof(StatusGlowColor));
        OnPropertyChanged(nameof(AmbientColor));
        Telegram?.RefreshThemeColors();
    }

    // --- Акцент (Аметист / Сталь / Графит) ---
    public string UiAccent
    {
        get => _settings.Current.UiAccent is "Amethyst" or "Steel" or "Graphite" ? _settings.Current.UiAccent : "Amethyst";
        set
        {
            var v = value is "Amethyst" or "Steel" or "Graphite" ? value : "Amethyst";
            if (_settings.Current.UiAccent == v) return;
            _settings.Current.UiAccent = v;
            _settings.Save();
            ApplyUiThemeResources();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAccentAmethyst));
            OnPropertyChanged(nameof(IsAccentSteel));
            OnPropertyChanged(nameof(IsAccentGraphite));
            TitleBarColorChanged?.Invoke(ZapretGUI.Theme.ThemeManager.WindowColor);
        }
    }
    public bool IsAccentAmethyst => UiAccent == "Amethyst";
    public bool IsAccentSteel => UiAccent == "Steel";
    public bool IsAccentGraphite => UiAccent == "Graphite";
    public RelayCommand SetAccentCommand { get; private set; } = null!;

    public System.Windows.Media.Color AppThemeColor => _appThemeColor;

    public string AppThemeColorHex
    {
        get => _appThemeColorHex;
        set
        {
            if (SetField(ref _appThemeColorHex, value))
            {
                if (TryParseHexColor(value, out var col))
                {
                    ApplyAppThemeColor(col, updateHex: false, updateSliders: true);
                }
            }
        }
    }

    public int AppThemeR
    {
        get => _appThemeColor.R;
        set
        {
            if (_appThemeColor.R != value)
            {
                var newCol = System.Windows.Media.Color.FromRgb((byte)Math.Clamp(value, 0, 255), _appThemeColor.G, _appThemeColor.B);
                ApplyAppThemeColor(newCol, updateHex: true, updateSliders: false);
            }
        }
    }

    public int AppThemeG
    {
        get => _appThemeColor.G;
        set
        {
            if (_appThemeColor.G != value)
            {
                var newCol = System.Windows.Media.Color.FromRgb(_appThemeColor.R, (byte)Math.Clamp(value, 0, 255), _appThemeColor.B);
                ApplyAppThemeColor(newCol, updateHex: true, updateSliders: false);
            }
        }
    }

    public int AppThemeB
    {
        get => _appThemeColor.B;
        set
        {
            if (_appThemeColor.B != value)
            {
                var newCol = System.Windows.Media.Color.FromRgb(_appThemeColor.R, _appThemeColor.G, (byte)Math.Clamp(value, 0, 255));
                ApplyAppThemeColor(newCol, updateHex: true, updateSliders: false);
            }
        }
    }

    public void ApplyAppThemeColor(System.Windows.Media.Color col, bool updateHex = false, bool updateSliders = false)
    {
        _appThemeColor = col;
        string hexStr = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
        if (updateHex)
        {
            _appThemeColorHex = hexStr;
            OnPropertyChanged(nameof(AppThemeColorHex));
        }

        if (updateSliders)
        {
            OnPropertyChanged(nameof(AppThemeR));
            OnPropertyChanged(nameof(AppThemeG));
            OnPropertyChanged(nameof(AppThemeB));
        }

        // Палитра окна задаётся ThemeManager (Light/Dark); здесь только сохраняем значение.
        OnPropertyChanged(nameof(AppThemeColor));

        // Debounce heavy derivations, DWM titlebar calls and disk saves (120ms)
        if (_themeDebounceTimer == null)
        {
            _themeDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _themeDebounceTimer.Tick += (_, _) =>
            {
                _themeDebounceTimer.Stop();
                CommitThemeColorChange();
            };
        }
        _themeDebounceTimer.Stop();
        _themeDebounceTimer.Start();
    }

    private void CommitThemeColorChange()
    {
        var col = _appThemeColor;
        _settings.Current.AppThemeColor = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
        _settings.Save();

        // Единственный источник палитры — ThemeManager.
        ApplyUiThemeResources();
        TitleBarColorChanged?.Invoke(ZapretGUI.Theme.ThemeManager.WindowColor);
    }

    // --- 2. LIQUID SILK WAVE COLOR ---
    private System.Windows.Media.Color _waveCustomColor = System.Windows.Media.Color.FromRgb(0x00, 0xD2, 0xFF);
    private string _waveColorHex = "#00D2FF";

    public string WaveColorHex
    {
        get => _waveColorHex;
        set
        {
            if (SetField(ref _waveColorHex, value))
            {
                if (TryParseHexColor(value, out var col))
                {
                    ApplyWaveColor(col, updateHex: false, updateSliders: true);
                }
            }
        }
    }

    public int WaveR
    {
        get => _waveCustomColor.R;
        set
        {
            if (_waveCustomColor.R != value)
            {
                var newCol = System.Windows.Media.Color.FromRgb((byte)Math.Clamp(value, 0, 255), _waveCustomColor.G, _waveCustomColor.B);
                ApplyWaveColor(newCol, updateHex: true, updateSliders: false);
            }
        }
    }

    public int WaveG
    {
        get => _waveCustomColor.G;
        set
        {
            if (_waveCustomColor.G != value)
            {
                var newCol = System.Windows.Media.Color.FromRgb(_waveCustomColor.R, (byte)Math.Clamp(value, 0, 255), _waveCustomColor.B);
                ApplyWaveColor(newCol, updateHex: true, updateSliders: false);
            }
        }
    }

    public int WaveB
    {
        get => _waveCustomColor.B;
        set
        {
            if (_waveCustomColor.B != value)
            {
                var newCol = System.Windows.Media.Color.FromRgb(_waveCustomColor.R, _waveCustomColor.G, (byte)Math.Clamp(value, 0, 255));
                ApplyWaveColor(newCol, updateHex: true, updateSliders: false);
            }
        }
    }

    public void ApplyWaveColor(System.Windows.Media.Color col, bool updateHex = false, bool updateSliders = false)
    {
        _waveCustomColor = col;
        string hexStr = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
        if (updateHex)
        {
            _waveColorHex = hexStr;
            OnPropertyChanged(nameof(WaveColorHex));
        }

        if (updateSliders)
        {
            OnPropertyChanged(nameof(WaveR));
            OnPropertyChanged(nameof(WaveG));
            OnPropertyChanged(nameof(WaveB));
        }

        WaveOnlineLightColor = col;
        OnPropertyChanged(nameof(WaveOnlineLightColor));

        if (_waveDebounceTimer == null)
        {
            _waveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _waveDebounceTimer.Tick += (_, _) =>
            {
                _waveDebounceTimer.Stop();
                CommitWaveColorChange();
            };
        }
        _waveDebounceTimer.Stop();
        _waveDebounceTimer.Start();
    }

    private void CommitWaveColorChange()
    {
        var col = _waveCustomColor;
        string hexStr = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
        _settings.Current.WaveColor = hexStr;
        _settings.Save();

        WaveOnlineBaseColor = System.Windows.Media.Color.FromRgb(
            ClampByte(col.R * 0.45),
            ClampByte(col.G * 0.45),
            ClampByte(col.B * 0.55));
        WaveOnlineCoreColor = System.Windows.Media.Color.FromRgb(
            ClampByte(col.R + (255 - col.R) * 0.75),
            ClampByte(col.G + (255 - col.G) * 0.75),
            ClampByte(col.B + (255 - col.B) * 0.75));

        OnPropertyChanged(nameof(WaveOnlineBaseColor));
        OnPropertyChanged(nameof(WaveOnlineLightColor));
        OnPropertyChanged(nameof(WaveOnlineCoreColor));
        OnPropertyChanged(nameof(WaveCoreColor));
        OnPropertyChanged(nameof(WaveCyanColor));
        OnPropertyChanged(nameof(WaveBlueColor));
        OnPropertyChanged(nameof(WaveGlowColor));
    }

    // --- 3. PRIMARY ACCENT COLOR (Buttons, Indicators, Glow) ---
    private System.Windows.Media.Color _accentCustomColor = System.Windows.Media.Color.FromRgb(0x3B, 0x82, 0xF6);
    private string _accentColorHex = "#3B82F6";

    public string AccentColorHex
    {
        get => _accentColorHex;
        set
        {
            if (SetField(ref _accentColorHex, value))
            {
                if (TryParseHexColor(value, out var col))
                {
                    ApplyAccentColor(col, updateHex: false, updateSliders: true);
                }
            }
        }
    }

    public int AccentR
    {
        get => _accentCustomColor.R;
        set
        {
            if (_accentCustomColor.R != value)
            {
                var newCol = System.Windows.Media.Color.FromRgb((byte)Math.Clamp(value, 0, 255), _accentCustomColor.G, _accentCustomColor.B);
                ApplyAccentColor(newCol, updateHex: true, updateSliders: false);
            }
        }
    }

    public int AccentG
    {
        get => _accentCustomColor.G;
        set
        {
            if (_accentCustomColor.G != value)
            {
                var newCol = System.Windows.Media.Color.FromRgb(_accentCustomColor.R, (byte)Math.Clamp(value, 0, 255), _accentCustomColor.B);
                ApplyAccentColor(newCol, updateHex: true, updateSliders: false);
            }
        }
    }

    public int AccentB
    {
        get => _accentCustomColor.B;
        set
        {
            if (_accentCustomColor.B != value)
            {
                var newCol = System.Windows.Media.Color.FromRgb(_accentCustomColor.R, _accentCustomColor.G, (byte)Math.Clamp(value, 0, 255));
                ApplyAccentColor(newCol, updateHex: true, updateSliders: false);
            }
        }
    }

    public void ApplyAccentColor(System.Windows.Media.Color col, bool updateHex = false, bool updateSliders = false)
    {
        _accentCustomColor = col;
        string hexStr = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
        if (updateHex)
        {
            _accentColorHex = hexStr;
            OnPropertyChanged(nameof(AccentColorHex));
        }

        if (updateSliders)
        {
            OnPropertyChanged(nameof(AccentR));
            OnPropertyChanged(nameof(AccentG));
            OnPropertyChanged(nameof(AccentB));
        }

        _sidebarAccentHex = hexStr;
        _sidebarAccentBrush = new SolidColorBrush(col);
        _accentBrush = _sidebarAccentBrush;

        OnPropertyChanged(nameof(AccentBrush));
        OnPropertyChanged(nameof(SidebarAccentBrush));
        OnPropertyChanged(nameof(SidebarAccentHex));

        if (_accentDebounceTimer == null)
        {
            _accentDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _accentDebounceTimer.Tick += (_, _) =>
            {
                _accentDebounceTimer.Stop();
                CommitAccentColorChange();
            };
        }
        _accentDebounceTimer.Stop();
        _accentDebounceTimer.Start();
    }

    private void CommitAccentColorChange()
    {
        var col = _accentCustomColor;
        string hexStr = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
        _settings.Current.AccentColor = hexStr;
        _settings.Save();

        _sidebarAccentBrush.Freeze();
        // Акцент фиксирован палитрой ThemeManager — ресурсы не переопределяем.
    }

    // Живой трёхстопный градиент акцента: глубокий индиго → акцент → ледяной блик
    private static LinearGradientBrush CreateAccentGradient(System.Windows.Media.Color accent)
    {
        var brush = new LinearGradientBrush { StartPoint = new System.Windows.Point(0, 0), EndPoint = new System.Windows.Point(1, 1) };
        brush.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromRgb(
            ClampByte(accent.R * 0.62), ClampByte(accent.G * 0.62), ClampByte(accent.B * 0.80)), 0));
        brush.GradientStops.Add(new GradientStop(accent, 0.55));
        brush.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromRgb(
            ClampByte(accent.R + (255 - accent.R) * 0.30),
            ClampByte(accent.G + (255 - accent.G) * 0.30),
            ClampByte(accent.B + (255 - accent.B) * 0.12)), 1));
        brush.Freeze();
        return brush;
    }

    // Color derivation algorithms for adaptive light / dark themes
    public static System.Windows.Media.Color DeriveSidebarBg(System.Windows.Media.Color baseCol)
    {
        double lum = 0.299 * baseCol.R + 0.587 * baseCol.G + 0.114 * baseCol.B;
        if (lum > 140)
            return System.Windows.Media.Color.FromRgb(0xE3, 0xEE, 0xF9);
        return System.Windows.Media.Color.FromRgb(
            ClampByte(baseCol.R * 0.88),
            ClampByte(baseCol.G * 0.88),
            ClampByte(baseCol.B * 0.88));
    }

    public static System.Windows.Media.Color DeriveMainBg(System.Windows.Media.Color baseCol)
    {
        return baseCol;
    }

    public static System.Windows.Media.Color DeriveCardBg(System.Windows.Media.Color baseCol)
    {
        double lum = 0.299 * baseCol.R + 0.587 * baseCol.G + 0.114 * baseCol.B;
        if (lum > 140)
            return System.Windows.Media.Color.FromRgb(0xFF, 0xFF, 0xFF);
        return System.Windows.Media.Color.FromArgb(
            234,
            ClampByte(baseCol.R + 12),
            ClampByte(baseCol.G + 16),
            ClampByte(baseCol.B + 24));
    }

    public static System.Windows.Media.Color DeriveCardBorder(System.Windows.Media.Color baseCol)
    {
        double lum = 0.299 * baseCol.R + 0.587 * baseCol.G + 0.114 * baseCol.B;
        if (lum > 140)
            return System.Windows.Media.Color.FromRgb(0xE2, 0xE8, 0xF0);
        return System.Windows.Media.Color.FromArgb(22, 255, 255, 255); // #16FFFFFF
    }

    public static System.Windows.Media.Color DeriveCardHover(System.Windows.Media.Color baseCol)
    {
        double lum = 0.299 * baseCol.R + 0.587 * baseCol.G + 0.114 * baseCol.B;
        if (lum > 140)
            return System.Windows.Media.Color.FromRgb(0xF8, 0xFA, 0xFC);
        return System.Windows.Media.Color.FromArgb(
            242,
            ClampByte(baseCol.R + 19),
            ClampByte(baseCol.G + 24),
            ClampByte(baseCol.B + 34));
    }

    public static System.Windows.Media.Color DeriveSubCardBg(System.Windows.Media.Color baseCol)
    {
        double lum = 0.299 * baseCol.R + 0.587 * baseCol.G + 0.114 * baseCol.B;
        if (lum > 140)
            return System.Windows.Media.Color.FromRgb(0xF1, 0xF5, 0xF9);
        return System.Windows.Media.Color.FromArgb(
            205,
            ClampByte(baseCol.R + 22),
            ClampByte(baseCol.G + 28),
            ClampByte(baseCol.B + 40));
    }

    public static System.Windows.Media.Color DeriveSubCardBorder(System.Windows.Media.Color baseCol)
    {
        double lum = 0.299 * baseCol.R + 0.587 * baseCol.G + 0.114 * baseCol.B;
        if (lum > 140)
            return System.Windows.Media.Color.FromRgb(0xE2, 0xE8, 0xF0);
        return System.Windows.Media.Color.FromArgb(20, 255, 255, 255); // #14FFFFFF
    }

    public static System.Windows.Media.Color DeriveActive(System.Windows.Media.Color baseCol)
    {
        double lum = 0.299 * baseCol.R + 0.587 * baseCol.G + 0.114 * baseCol.B;
        if (lum > 140)
            return System.Windows.Media.Color.FromRgb(0xDB, 0xEA, 0xFE);
        return System.Windows.Media.Color.FromRgb(
            ClampByte(baseCol.R + 12),
            ClampByte(baseCol.G + 20),
            ClampByte(baseCol.B + 32));
    }

    public static System.Windows.Media.Color DeriveHover(System.Windows.Media.Color baseCol)
    {
        double lum = 0.299 * baseCol.R + 0.587 * baseCol.G + 0.114 * baseCol.B;
        if (lum > 140)
            return System.Windows.Media.Color.FromRgb(0xE2, 0xED, 0xF9);
        return System.Windows.Media.Color.FromRgb(
            ClampByte(baseCol.R + 11),
            ClampByte(baseCol.G + 17),
            ClampByte(baseCol.B + 28));
    }

    public static System.Windows.Media.Color DeriveBorder(System.Windows.Media.Color baseCol)
    {
        double lum = 0.299 * baseCol.R + 0.587 * baseCol.G + 0.114 * baseCol.B;
        if (lum > 140)
            return System.Windows.Media.Color.FromRgb(0xCB, 0xDC, 0xEE);
        return System.Windows.Media.Color.FromArgb(20, 255, 255, 255); // #14FFFFFF
    }

    // Dynamic Brushes
    private SolidColorBrush _windowBackgroundBrush = new(System.Windows.Media.Color.FromRgb(0x06, 0x0A, 0x14));
    private SolidColorBrush _mainAreaBackgroundBrush = new(System.Windows.Media.Color.FromArgb(0, 0, 0, 0));
    private SolidColorBrush _sidebarBackgroundBrush = new(System.Windows.Media.Color.FromArgb(0xB8, 0x08, 0x0D, 0x17));
    private SolidColorBrush _sidebarBorderBrush = new(System.Windows.Media.Color.FromArgb(0x40, 0x38, 0xBD, 0xF8));
    private SolidColorBrush _sidebarActiveItemBrush = new(System.Windows.Media.Color.FromArgb(0xD0, 0x12, 0x23, 0x3D));
    private SolidColorBrush _sidebarHoverItemBrush = new(System.Windows.Media.Color.FromArgb(0x60, 0x10, 0x1D, 0x33));
    private SolidColorBrush _sidebarAccentBrush = new(System.Windows.Media.Color.FromRgb(0x38, 0xBD, 0xF8));
    private string _sidebarAccentHex = "#38BDF8";
    private SolidColorBrush _accentBrush = new(System.Windows.Media.Color.FromRgb(0x38, 0xBD, 0xF8));
    private SolidColorBrush _surfaceCardBrush = new(System.Windows.Media.Color.FromArgb(0xB0, 0x0F, 0x18, 0x29));
    private SolidColorBrush _surfaceCardBorderBrush = new(System.Windows.Media.Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
    private SolidColorBrush _surfaceCardHoverBrush = new(System.Windows.Media.Color.FromArgb(0xD0, 0x14, 0x21, 0x37));
    private SolidColorBrush _subCardBackgroundBrush = new(System.Windows.Media.Color.FromArgb(0x90, 0x10, 0x19, 0x2B));
    private SolidColorBrush _subCardBorderBrush = new(System.Windows.Media.Color.FromArgb(0x50, 0x3A, 0x5A, 0x8C));

    public SolidColorBrush WindowBackgroundBrush => _windowBackgroundBrush;
    public SolidColorBrush MainAreaBackgroundBrush => _mainAreaBackgroundBrush;
    public SolidColorBrush SidebarBackgroundBrush => _sidebarBackgroundBrush;
    public SolidColorBrush SidebarBorderBrush => _sidebarBorderBrush;
    public SolidColorBrush SidebarActiveItemBrush => _sidebarActiveItemBrush;
    public SolidColorBrush SidebarHoverItemBrush => _sidebarHoverItemBrush;
    public SolidColorBrush SidebarAccentBrush => _sidebarAccentBrush;
    public SolidColorBrush AccentBrush => _accentBrush;
    public SolidColorBrush SurfaceCardBrush => _surfaceCardBrush;
    public SolidColorBrush SurfaceCardBorderBrush => _surfaceCardBorderBrush;
    public SolidColorBrush SurfaceCardHoverBrush => _surfaceCardHoverBrush;
    public SolidColorBrush SubCardBackgroundBrush => _subCardBackgroundBrush;
    public SolidColorBrush SubCardBorderBrush => _subCardBorderBrush;
    public string SidebarAccentHex => _sidebarAccentHex;

    // --- WAVE BLUR (Soft Diffuse Silk Glow) ---
    private bool _isWaveBlurEnabled;
    private double _waveBlurRadiusValue = 16.0;

    public bool IsWaveBlurEnabled
    {
        get => _isWaveBlurEnabled;
        set
        {
            if (SetField(ref _isWaveBlurEnabled, value))
            {
                _settings.Current.IsWaveBlurEnabled = value;
                _settings.Save();
                OnPropertyChanged(nameof(WaveBlurRadius));
            }
        }
    }

    public double WaveBlurRadiusValue
    {
        get => _waveBlurRadiusValue;
        set
        {
            if (SetField(ref _waveBlurRadiusValue, value))
            {
                _settings.Current.WaveBlurRadius = value;
                _settings.Save();
                if (_isWaveBlurEnabled)
                {
                    OnPropertyChanged(nameof(WaveBlurRadius));
                }
            }
        }
    }

    public double WaveBlurRadius => _isWaveBlurEnabled ? _waveBlurRadiusValue : 0.0;
    public RelayCommand ToggleWaveBlurCommand { get; private set; } = null!;
    public RelayCommand SetWaveBlurRadiusCommand { get; private set; } = null!;

    // --- CURATED WAVE COLOR PRESETS ---
    public string WavePreset
    {
        get => _settings.Current.WavePreset;
        set
        {
            if (_settings.Current.WavePreset != value)
            {
                _settings.Current.WavePreset = value;
                _settings.Save();
                string hex = value switch
                {
                    "Sapphire" => "#3B82F6",
                    "Violet" => "#A855F7",
                    "Emerald" => "#10B981",
                    "Ruby" => "#F43F5E",
                    "Sunset" => "#F59E0B",
                    "Ice" => "#E2E8F0",
                    _ => "#00D2FF" // "Cyan"
                };
                WaveColorHex = hex;
                OnPropertyChanged();
                NotifyWavePresetSelections();
            }
        }
    }

    public void NotifyWavePresetSelections()
    {
        OnPropertyChanged(nameof(IsWaveCyan));
        OnPropertyChanged(nameof(IsWaveSapphire));
        OnPropertyChanged(nameof(IsWaveViolet));
        OnPropertyChanged(nameof(IsWaveEmerald));
        OnPropertyChanged(nameof(IsWaveRuby));
        OnPropertyChanged(nameof(IsWaveSunset));
        OnPropertyChanged(nameof(IsWaveIce));
    }

    public bool IsWaveCyan => WavePreset == "Cyan" || (WaveColorHex?.Equals("#00D2FF", StringComparison.OrdinalIgnoreCase) ?? false);
    public bool IsWaveSapphire => WavePreset == "Sapphire" || (WaveColorHex?.Equals("#3B82F6", StringComparison.OrdinalIgnoreCase) ?? false);
    public bool IsWaveViolet => WavePreset == "Violet" || (WaveColorHex?.Equals("#A855F7", StringComparison.OrdinalIgnoreCase) ?? false) || (WaveColorHex?.Equals("#C084FC", StringComparison.OrdinalIgnoreCase) ?? false);
    public bool IsWaveEmerald => WavePreset == "Emerald" || (WaveColorHex?.Equals("#10B981", StringComparison.OrdinalIgnoreCase) ?? false);
    public bool IsWaveRuby => WavePreset == "Ruby" || (WaveColorHex?.Equals("#F43F5E", StringComparison.OrdinalIgnoreCase) ?? false) || (WaveColorHex?.Equals("#F87171", StringComparison.OrdinalIgnoreCase) ?? false);
    public bool IsWaveSunset => WavePreset == "Sunset" || (WaveColorHex?.Equals("#F59E0B", StringComparison.OrdinalIgnoreCase) ?? false) || (WaveColorHex?.Equals("#FB923C", StringComparison.OrdinalIgnoreCase) ?? false);
    public bool IsWaveIce => WavePreset == "Ice" || (WaveColorHex?.Equals("#E2E8F0", StringComparison.OrdinalIgnoreCase) ?? false);

    // --- CURATED APP THEMES (Liquid Glass, Cyberpunk, Obsidian, Space, etc.) ---
    public string MenuTheme
    {
        get => _settings.Current.MenuTheme;
        set
        {
            if (_settings.Current.MenuTheme != value)
            {
                _settings.Current.MenuTheme = value;
                _settings.Save();
                string hex = value switch
                {
                    "OledBlack" => "#08090D",
                    "CyberPurple" => "#120A24",
                    "Emerald" => "#061510",
                    "Sunset" => "#180914",
                    "LightGlass" => "#EAF2FB",
                    _ => "#0B0C10" // "Space" / Obsidian default
                };
                // Старые цветовые темы сведены к двум: LightGlass -> светлая, остальные -> тёмная.
                UiTheme = value == "LightGlass" ? "Light" : "Dark";
                _ = hex;
                OnPropertyChanged();
                NotifyThemeSelections();
            }
        }
    }

    public void NotifyThemeSelections()
    {
        OnPropertyChanged(nameof(IsSpaceTheme));
        OnPropertyChanged(nameof(IsOledBlackTheme));
        OnPropertyChanged(nameof(IsCyberPurpleTheme));
        OnPropertyChanged(nameof(IsEmeraldTheme));
        OnPropertyChanged(nameof(IsSunsetTheme));
        OnPropertyChanged(nameof(IsLightGlassTheme));
    }

    public bool IsSpaceTheme => MenuTheme == "Space" || (AppThemeColorHex?.Equals("#0B0C10", StringComparison.OrdinalIgnoreCase) ?? false) || (AppThemeColorHex?.Equals("#0B132B", StringComparison.OrdinalIgnoreCase) ?? false) || (AppThemeColorHex?.Equals("#070B14", StringComparison.OrdinalIgnoreCase) ?? false);
    public bool IsOledBlackTheme => MenuTheme == "OledBlack" || (AppThemeColorHex?.Equals("#08090D", StringComparison.OrdinalIgnoreCase) ?? false) || (AppThemeColorHex?.Equals("#000000", StringComparison.OrdinalIgnoreCase) ?? false);
    public bool IsCyberPurpleTheme => MenuTheme == "CyberPurple" || (AppThemeColorHex?.Equals("#120A24", StringComparison.OrdinalIgnoreCase) ?? false);
    public bool IsEmeraldTheme => MenuTheme == "Emerald" || (AppThemeColorHex?.Equals("#061510", StringComparison.OrdinalIgnoreCase) ?? false);
    public bool IsSunsetTheme => MenuTheme == "Sunset" || (AppThemeColorHex?.Equals("#180914", StringComparison.OrdinalIgnoreCase) ?? false) || (AppThemeColorHex?.Equals("#180C07", StringComparison.OrdinalIgnoreCase) ?? false);
    public bool IsLightGlassTheme => MenuTheme == "LightGlass" || (AppThemeColorHex?.Equals("#EAF2FB", StringComparison.OrdinalIgnoreCase) ?? false);

    public string MenuAccent
    {
        get => _settings.Current.MenuAccent;
        set
        {
            if (_settings.Current.MenuAccent != value)
            {
                _settings.Current.MenuAccent = value;
                _settings.Save();
                string hex = value switch
                {
                    "Emerald" => "#10B981",
                    "Violet" => "#A855F7",
                    "Orange" => "#F97316",
                    "Crimson" => "#EF4444",
                    "White" => "#F1F5F9",
                    _ => "#38BDF8"
                };
                AccentColorHex = hex;
                OnPropertyChanged();
            }
        }
    }

    private System.Windows.Media.Color _waveOnlineBaseColor = System.Windows.Media.Color.FromRgb(0x1D, 0x4E, 0xD8);
    private System.Windows.Media.Color _waveOnlineLightColor = System.Windows.Media.Color.FromRgb(0x00, 0xD2, 0xFF);
    private System.Windows.Media.Color _waveOnlineCoreColor = System.Windows.Media.Color.FromRgb(0xE0, 0xF2, 0xFE);

    public System.Windows.Media.Color WaveOnlineBaseColor
    {
        get => _waveOnlineBaseColor;
        private set => SetField(ref _waveOnlineBaseColor, value);
    }

    public System.Windows.Media.Color WaveOnlineLightColor
    {
        get => _waveOnlineLightColor;
        private set => SetField(ref _waveOnlineLightColor, value);
    }

    public System.Windows.Media.Color WaveOnlineCoreColor
    {
        get => _waveOnlineCoreColor;
        private set => SetField(ref _waveOnlineCoreColor, value);
    }

    public string FontChoice
    {
        get => _settings.Current.FontChoice;
        set
        {
            if (_settings.Current.FontChoice != value)
            {
                _settings.Current.FontChoice = value;
                _settings.Save();
                UpdateTypography();
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsFontSegoe));
                OnPropertyChanged(nameof(IsFontInter));
            }
        }
    }

    public bool IsFontSegoe => FontChoice == "Segoe";
    public bool IsFontInter => FontChoice == "Inter";

    public string TextRenderingModeSetting
    {
        get => _settings.Current.TextRenderingMode;
        set
        {
            if (_settings.Current.TextRenderingMode != value)
            {
                _settings.Current.TextRenderingMode = value;
                _settings.Save();
                UpdateTypography();
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsTextRenderingGrayscale));
                OnPropertyChanged(nameof(IsTextRenderingClearType));
            }
        }
    }

    public bool IsTextRenderingGrayscale => TextRenderingModeSetting == "Grayscale";
    public bool IsTextRenderingClearType => TextRenderingModeSetting == "ClearType";

    private System.Windows.Media.FontFamily _currentFontFamily = new("Segoe UI Variable Text, Segoe UI, sans-serif");
    private System.Windows.Media.TextRenderingMode _currentTextRenderingMode = System.Windows.Media.TextRenderingMode.Grayscale;

    public System.Windows.Media.FontFamily CurrentFontFamily => _currentFontFamily;
    public System.Windows.Media.TextRenderingMode CurrentTextRenderingMode => _currentTextRenderingMode;
    public string ZapretVersionText => $"v{_tools.CurrentZapretVersion}";

    // --- Визуальные эффекты ---
    public bool EnableAmbientGlow
    {
        get => _settings.Current.EffectAmbientGlow;
        set
        {
            if (_settings.Current.EffectAmbientGlow == value) return;
            _settings.Current.EffectAmbientGlow = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public bool EnableWaveEffect
    {
        get => _settings.Current.EffectWave;
        set
        {
            if (_settings.Current.EffectWave == value) return;
            _settings.Current.EffectWave = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public bool EnableEspOverlay
    {
        get => _settings.Current.EffectEsp;
        set
        {
            if (_settings.Current.EffectEsp == value) return;
            _settings.Current.EffectEsp = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public bool EnableCardGlow
    {
        get => _settings.Current.EffectCardGlow;
        set
        {
            if (_settings.Current.EffectCardGlow == value) return;
            _settings.Current.EffectCardGlow = value;
            _settings.Save();
            ZapretGUI.Controls.CardSpotlight.GloballyEnabled = value;
            OnPropertyChanged();
        }
    }

    public bool EnableAnimations
    {
        get => _settings.Current.EffectAnimations;
        set
        {
            if (_settings.Current.EffectAnimations == value) return;
            _settings.Current.EffectAnimations = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Цвет фонового свечения и волны: зависит от состояния защиты.</summary>
    public string AmbientColor => StatusColor;

    /// <summary>Яркость фоновых эффектов: приглушены, когда обход выключен.</summary>
    public double AmbientIntensity => ProtectionState switch
    {
        ProtectionState.Connected => 1.0,
        ProtectionState.Connecting => 0.8,
        _ => 0.5
    };

    public bool ShowTelemetryCard
    {
        get => _settings.Current.ShowTelemetryStats;
        set
        {
            if (_settings.Current.ShowTelemetryStats != value)
            {
                _settings.Current.ShowTelemetryStats = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }
    }

    public void UpdateAppearance()
    {
        if (_uiTheme == "Light" && (_settings.Current.AppThemeColor == "#070B14" || _settings.Current.AppThemeColor == "#0B0C10" || _settings.Current.AppThemeColor == "#08090D" || string.IsNullOrWhiteSpace(_settings.Current.AppThemeColor)))
        {
            _settings.Current.AppThemeColor = "#EAF2FB";
        }
        else if (_uiTheme == "Dark" && (_settings.Current.AppThemeColor == "#070B14" || string.IsNullOrWhiteSpace(_settings.Current.AppThemeColor)))
        {
            _settings.Current.AppThemeColor = "#0B0C10";
        }

        // 1. App Theme
        string themeHex = string.IsNullOrWhiteSpace(_settings.Current.AppThemeColor) ? "#EAF2FB" : _settings.Current.AppThemeColor;
        if (TryParseHexColor(themeHex, out var themeCol))
        {
            ApplyAppThemeColor(themeCol, updateHex: true, updateSliders: true);
        }

        // 2. Wave Color
        string waveHex = string.IsNullOrWhiteSpace(_settings.Current.WaveColor) ? "#00D2FF" : _settings.Current.WaveColor;
        if (TryParseHexColor(waveHex, out var waveCol))
        {
            ApplyWaveColor(waveCol, updateHex: true, updateSliders: true);
        }

        // 3. Accent Color
        string accentHex = string.IsNullOrWhiteSpace(_settings.Current.AccentColor) || _settings.Current.AccentColor == "#38BDF8" ? "#3B82F6" : _settings.Current.AccentColor;
        if (TryParseHexColor(accentHex, out var accentCol))
        {
            ApplyAccentColor(accentCol, updateHex: true, updateSliders: true);
        }

        UpdateTypography();
    }

    private void UpdateTypography()
    {
        _currentFontFamily = FontChoice == "Inter"
            ? new System.Windows.Media.FontFamily(new Uri("pack://application:,,,/ZapretDesktop;component/Fonts/"), "./#Inter, Segoe UI, sans-serif")
            : new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI, sans-serif");

        _currentTextRenderingMode = TextRenderingModeSetting == "ClearType"
            ? System.Windows.Media.TextRenderingMode.ClearType
            : System.Windows.Media.TextRenderingMode.Grayscale;

        OnPropertyChanged(nameof(CurrentFontFamily));
        OnPropertyChanged(nameof(CurrentTextRenderingMode));
    }

    #endregion

    public string WaveCoreColor => IsConnected ? "#E0F2FE" : "#64748B";
    public string WaveCyanColor => IsConnected ? "#38BDF8" : "#475569";
    public string WaveBlueColor => IsConnected ? "#2563EB" : "#334155";
    public string WaveDeepNavyColor => IsConnected ? "#1E3A8A" : "#1E293B";
    public string WaveGlowColor => IsConnected ? "#00F0FF" : "#334155";
    public double WaveOpacity => IsConnected ? 0.90 : 0.28;

    public bool IsStandaloneMode
    {
        get => _manager.Mode == ExecutionMode.Standalone;
        set
        {
            if (value)
            {
                _manager.Mode = ExecutionMode.Standalone;
                _settings.Current.Mode = ExecutionMode.Standalone;
                _settings.Save();
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsServiceMode));
                OnPropertyChanged(nameof(CurrentModeName));
            }
        }
    }

    public bool IsServiceMode
    {
        get => _manager.Mode == ExecutionMode.WindowsService;
        set
        {
            if (value)
            {
                _manager.Mode = ExecutionMode.WindowsService;
                _settings.Current.Mode = ExecutionMode.WindowsService;
                _settings.Save();
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsStandaloneMode));
                OnPropertyChanged(nameof(CurrentModeName));
            }
        }
    }

    public string CurrentModeName => _manager.Mode == ExecutionMode.Standalone ? "Фоновый процесс" : "Служба Windows";

    public bool MinimizeToTray
    {
        get => _settings.Current.MinimizeToTray;
        set
        {
            _settings.Current.MinimizeToTray = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public bool AutoStartWithWindows
    {
        get => _settings.Current.AutoStartWithWindows;
        set
        {
            if (_settings.Current.AutoStartWithWindows != value)
            {
                _settings.Current.AutoStartWithWindows = value;
                _settings.Save();
                OnPropertyChanged();

                Task.Run(() =>
                {
                    var res = _settings.SetAutoStart(value);
                    if (!res.Success)
                    {
                        WpfApp.Current?.Dispatcher.Invoke(() =>
                        {
                            _settings.Current.AutoStartWithWindows = !value;
                            _settings.Save();
                            OnPropertyChanged();
                        });
                        OnLogMessage($"[!] Ошибка настройки автозапуска: {res.Error}");
                    }
                });
            }
        }
    }

    public bool AutoStartProtectionWithApp
    {
        get => _settings.Current.AutoStartProtectionWithApp;
        set
        {
            if (_settings.Current.AutoStartProtectionWithApp != value)
            {
                _settings.Current.AutoStartProtectionWithApp = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }
    }

    public bool AutoPauseOnVpn
    {
        get => _settings.Current.AutoPauseOnVpn;
        set
        {
            if (_settings.Current.AutoPauseOnVpn != value)
            {
                _settings.Current.AutoPauseOnVpn = value;
                _settings.Save();
                OnPropertyChanged();
                if (value) _vpnWatcher.CheckVpnState();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetField(ref _isBusy, value))
            {
                WpfApp.Current?.Dispatcher?.InvokeAsync(() => System.Windows.Input.CommandManager.InvalidateRequerySuggested());
            }
        }
    }

    public bool IsTesting
    {
        get => _isTesting;
        set
        {
            if (SetField(ref _isTesting, value))
            {
                WpfApp.Current?.Dispatcher?.InvokeAsync(() => System.Windows.Input.CommandManager.InvalidateRequerySuggested());
            }
        }
    }

    public bool IsBenchmarking
    {
        get => _isBenchmarking;
        set
        {
            if (SetField(ref _isBenchmarking, value))
            {
                WpfApp.Current?.Dispatcher?.InvokeAsync(() => System.Windows.Input.CommandManager.InvalidateRequerySuggested());
            }
        }
    }

    public bool ManageTcpTimestamps
    {
        get => _settings.Current.ManageTcpTimestamps;
        set
        {
            if (_settings.Current.ManageTcpTimestamps != value)
            {
                _settings.Current.ManageTcpTimestamps = value;
                _manager.ManageTcpTimestamps = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }
    }

    public bool IsBenchmarkPaused
    {
        get => _isBenchmarkPaused;
        set
        {
            if (SetField(ref _isBenchmarkPaused, value))
            {
                OnPropertyChanged(nameof(BenchmarkPauseButtonText));
            }
        }
    }

    public string BenchmarkPauseButtonText => IsBenchmarkPaused ? "Возобновить" : "Пауза";

    public System.Collections.ObjectModel.ObservableCollection<TestTarget> UserDomainTestResults { get; } = new();
    public bool HasUserDomainTestResults => UserDomainTestResults.Count > 0;

    public bool IsTestingUserDomains
    {
        get => _isTestingUserDomains;
        set
        {
            if (SetField(ref _isTestingUserDomains, value))
            {
                OnPropertyChanged(nameof(CanTestUserDomains));
            }
        }
    }

    public bool CanTestUserDomains => !IsTestingUserDomains;

    public string UserDomainTestStatus
    {
        get => _userDomainTestStatus;
        set => SetField(ref _userDomainTestStatus, value);
    }

    public string BenchmarkProgressText
    {
        get => _benchmarkProgressText;
        set
        {
            if (SetField(ref _benchmarkProgressText, value))
            {
                OnPropertyChanged(nameof(HasBenchmarkProgress));
            }
        }
    }

    public string UptimeText
    {
        get => _uptimeText;
        set => SetField(ref _uptimeText, value);
    }

    public string MemoryText
    {
        get => _memoryText;
        set => SetField(ref _memoryText, value);
    }

    public string PingSummaryText
    {
        get => _pingSummaryText;
        set => SetField(ref _pingSummaryText, value);
    }

    public string SelectedListFile
    {
        get => _selectedListFile;
        set
        {
            if (string.Equals(_selectedListFile, value, StringComparison.OrdinalIgnoreCase))
                return;

            if (HasUnsavedListChanges())
            {
                var result = System.Windows.MessageBox.Show(
                    $"В списке '{_currentlyLoadedListFile}' есть несохранённые изменения.\n\nСохранить изменения перед переключением списка?",
                    "Несохранённые изменения",
                    System.Windows.MessageBoxButton.YesNoCancel,
                    System.Windows.MessageBoxImage.Warning);

                if (result == System.Windows.MessageBoxResult.Cancel)
                {
                    var previousFile = _currentlyLoadedListFile;
                    WpfApp.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        _selectedListFile = previousFile;
                        OnPropertyChanged(nameof(SelectedListFile));
                    });
                    return;
                }
                else if (result == System.Windows.MessageBoxResult.Yes)
                {
                    if (!_listManager.SaveListContent(_currentlyLoadedListFile, ListEditorText))
                    {
                        System.Windows.MessageBox.Show(
                            $"Не удалось сохранить список: {_listManager.LastError}",
                            "Ошибка сохранения",
                            System.Windows.MessageBoxButton.OK,
                            System.Windows.MessageBoxImage.Error);
                        var previousFile = _currentlyLoadedListFile;
                        WpfApp.Current?.Dispatcher.BeginInvoke(() =>
                        {
                            _selectedListFile = previousFile;
                            OnPropertyChanged(nameof(SelectedListFile));
                        });
                        return;
                    }
                    _originalListText = ListEditorText;
                    OnLogMessage($"[✓] Список {_currentlyLoadedListFile} сохранён перед переключением.");
                }
            }

            _selectedListFile = value;
            OnPropertyChanged(nameof(SelectedListFile));
            LoadCurrentList();
        }
    }

    public string ListEditorText
    {
        get => _listEditorText;
        set => SetField(ref _listEditorText, value);
    }

    public string NewDomainInput
    {
        get => _newDomainInput;
        set => SetField(ref _newDomainInput, value);
    }

    public ObservableCollection<string> AvailableListFiles { get; } = new()
    {
        "list-general-user.txt",
        "list-exclude-user.txt",
        "ipset-exclude-user.txt"
    };

    #region Game Filter Properties

    public string GameFilterMode
    {
        get => _gameFilterMode;
        set
        {
            if (SetField(ref _gameFilterMode, value))
            {
                OnPropertyChanged(nameof(GameFilterBadgeColor));
                OnPropertyChanged(nameof(IsGameFilterDisabled));
                OnPropertyChanged(nameof(IsGameFilterAll));
                OnPropertyChanged(nameof(IsGameFilterTcp));
                OnPropertyChanged(nameof(IsGameFilterUdp));
            }
        }
    }

    public bool IsGameFilterDisabled => GameFilterMode == "disabled";
    public bool IsGameFilterAll => GameFilterMode == "all";
    public bool IsGameFilterTcp => GameFilterMode == "tcp";
    public bool IsGameFilterUdp => GameFilterMode == "udp";

    public string GameFilterStatus
    {
        get => _gameFilterStatus;
        set => SetField(ref _gameFilterStatus, value);
    }

    public string GameFilterTcpRange
    {
        get => _gameFilterTcpRange;
        set => SetField(ref _gameFilterTcpRange, value);
    }

    public string GameFilterUdpRange
    {
        get => _gameFilterUdpRange;
        set => SetField(ref _gameFilterUdpRange, value);
    }

    public string GameFilterBadgeColor => GameFilterMode == "disabled" ? "#9B9893" : "#2F9E62";

    #endregion

    #region IPSet Filter Properties

    public string IpsetStatus
    {
        get => _ipsetStatus;
        set
        {
            if (SetField(ref _ipsetStatus, value))
            {
                OnPropertyChanged(nameof(IpsetStatusDescription));
                OnPropertyChanged(nameof(IpsetBadgeColor));
                OnPropertyChanged(nameof(IsIpsetLoaded));
                OnPropertyChanged(nameof(IsIpsetNone));
                OnPropertyChanged(nameof(IsIpsetAny));
            }
        }
    }

    public string IpsetStatusDescription => IpsetStatus switch
    {
        "loaded" => "Загружен (Только заблокированные IP)",
        "none" => "Отключен (none - обход для всех доменов)",
        "any" => "Любой IP (any - фильтрация всего трафика)",
        _ => IpsetStatus
    };

    public string IpsetBadgeColor => IpsetStatus switch
    {
        "loaded" => "#2F9E62",
        "none" => "#D9822B",
        "any" => "#2F7BD6",
        _ => "#9B9893"
    };

    public bool IsIpsetLoaded => IpsetStatus == "loaded";
    public bool IsIpsetNone => IpsetStatus == "none";
    public bool IsIpsetAny => IpsetStatus == "any";

    public bool IsIpsetUpdating
    {
        get => _isIpsetUpdating;
        set => SetField(ref _isIpsetUpdating, value);
    }

    #endregion

    #region Active Fakes Properties

    public string CurrentDiscordFake
    {
        get => _currentDiscordFake;
        set => SetField(ref _currentDiscordFake, value);
    }

    public string CurrentGameFake
    {
        get => _currentGameFake;
        set => SetField(ref _currentGameFake, value);
    }

    public string? SelectedDiscordFake
    {
        get => _selectedDiscordFake;
        set => SetField(ref _selectedDiscordFake, value);
    }

    public string? SelectedGameFake
    {
        get => _selectedGameFake;
        set => SetField(ref _selectedGameFake, value);
    }

    #endregion

    #region Auto-Update & Maintenance Properties

    public bool AutoUpdateCheckEnabled
    {
        get => _autoUpdateCheckEnabled;
        set
        {
            if (SetField(ref _autoUpdateCheckEnabled, value))
            {
                _tools.SetAutoUpdateCheck(value);
            }
        }
    }

    public bool IsCheckingUpdates
    {
        get => _isCheckingUpdates;
        set => SetField(ref _isCheckingUpdates, value);
    }

    public string UpdateStatusMessage
    {
        get => _updateStatusMessage;
        set => SetField(ref _updateStatusMessage, value);
    }

    public string MaintenanceStatusMessage
    {
        get => _maintenanceStatusMessage;
        set => SetField(ref _maintenanceStatusMessage, value);
    }

    #endregion

    #region App Self-Update (GitHub Releases) Properties

    public string CurrentAppVersion => _appUpdateService.CurrentVersion;

    public bool IsCheckingAppUpdate
    {
        get => _isCheckingAppUpdate;
        set
        {
            if (SetField(ref _isCheckingAppUpdate, value))
            {
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsAppUpdateDownloading
    {
        get => _isAppUpdateDownloading;
        set
        {
            if (SetField(ref _isAppUpdateDownloading, value))
            {
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public double AppUpdateProgressPercent
    {
        get => _appUpdateProgressPercent;
        set => SetField(ref _appUpdateProgressPercent, value);
    }

    public bool HasAppUpdate
    {
        get => _hasAppUpdate;
        set
        {
            if (SetField(ref _hasAppUpdate, value))
            {
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string LatestAppVersion
    {
        get => _latestAppVersion;
        set => SetField(ref _latestAppVersion, value);
    }

    public string AppUpdateChangelog
    {
        get => _appUpdateChangelog;
        set => SetField(ref _appUpdateChangelog, value);
    }

    public string AppUpdateDownloadUrl
    {
        get => _appUpdateDownloadUrl;
        set
        {
            if (SetField(ref _appUpdateDownloadUrl, value))
            {
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string AppUpdateStatusMessage
    {
        get => _appUpdateStatusMessage;
        set => SetField(ref _appUpdateStatusMessage, value);
    }

    public string AppUpdatePublishedDate
    {
        get => _appUpdatePublishedDate;
        set => SetField(ref _appUpdatePublishedDate, value);
    }

    #endregion

    // Navigation Commands
    public RelayCommand NavigateCommand { get; }
    public RelayCommand BackToHomeCommand { get; }
    public RelayCommand SwitchAppsTabCommand { get; }

    // Core Commands
    public RelayCommand TogglePowerCommand { get; }
    public RelayCommand RetryCommand { get; }
    public RelayCommand QuickTestCommand { get; }
    public RelayCommand QuickGameFilterCommand { get; }
    public RelayCommand QuickClearCacheCommand { get; }
    public RelayCommand RunTestsCommand { get; }
    public RelayCommand RunBenchmarkCommand { get; }
    public RelayCommand CancelBenchmarkCommand { get; }
    public RelayCommand ApplyConfigCommand { get; }
    public RelayCommand ApplyBenchmarkConfigCommand { get; }
    public RelayCommand SingleTestTargetCommand { get; }
    public RelayCommand SaveListCommand { get; }
    public RelayCommand AddDomainCommand { get; }
    public RelayCommand ClearLogsCommand { get; }

    // Service & Tool Commands
    public RelayCommand ApplyGameFilterCommand { get; }
    public RelayCommand SetGameFilterModeCommand { get; }
    public RelayCommand SetIpsetModeCommand { get; }
    public RelayCommand UpdateIpsetListCommand { get; }
    public RelayCommand ApplyDiscordFakeCommand { get; }
    public RelayCommand ApplyGameFakeCommand { get; }
    public RelayCommand CheckUpdatesNowCommand { get; }
    public RelayCommand ClearDiscordCacheCommand { get; }
    public RelayCommand CheckConflictsCommand { get; }

    // App Self-Update Commands
    public RelayCommand CheckAppUpdateCommand { get; }
    public RelayCommand ApplyAppUpdateCommand { get; }

    // Appearance Commands
    public RelayCommand SetAppThemeHexCommand { get; }
    public RelayCommand SetWaveHexCommand { get; }
    public RelayCommand SetAccentHexCommand { get; }
    public RelayCommand SetWavePresetCommand { get; }
    public RelayCommand SetMenuThemeCommand { get; }
    public RelayCommand SetMenuAccentCommand { get; }
    public RelayCommand SetFontChoiceCommand { get; }
    public RelayCommand SetTextRenderingModeCommand { get; }
    public RelayCommand ToggleBenchmarkPauseCommand { get; }
    public RelayCommand TestUserDomainsCommand { get; }
    public RelayCommand CancelUserDomainTestCommand { get; }
    public RelayCommand SetStandaloneModeCommand { get; }
    public RelayCommand SetServiceModeCommand { get; }

    public MainViewModel()
    {
        _manager = new ZapretManager();
        _diagnostics = new DiagnosticService();
        _listManager = new ListManager(_manager);
        _settings = new SettingsManager();
        _tools = new ZapretToolsService(_manager);
        _settings.Load();

        if (!string.IsNullOrEmpty(_settings.LastError))
        {
            OnLogMessage($"[!] Предупреждение настроек: {_settings.LastError}");
        }
        if (!string.IsNullOrEmpty(PayloadExtractor.LastError))
        {
            OnLogMessage($"[!] Предупреждение распаковщика: {PayloadExtractor.LastError}");
        }

        _manager.Mode = _settings.Current.Mode;
        _manager.ManageTcpTimestamps = _settings.Current.ManageTcpTimestamps;
        _manager.TcpTimestampsEnabledByApp = _settings.Current.TcpTimestampsEnabledByApp;

        _manager.TcpTimestampsOwnershipChanged += enabled =>
        {
            _settings.Current.TcpTimestampsEnabledByApp = enabled;
            _settings.Save();
        };

        _manager.UnexpectedExit += exitCode =>
        {
            WpfApp.Current?.Dispatcher?.InvokeAsync(() =>
            {
                ProtectionState = ProtectionState.Error;
                OnLogMessage($"[!] Процесс winws неожиданно завершился (код: {exitCode}).");
                UpdateStatusProperties();
            });
        };

        _uiTheme = _settings.Current.UiTheme is "Dark" or "Light" ? _settings.Current.UiTheme : "Dark";
        _telegramProxyManager = new TelegramProxyManager();
        Telegram = new TelegramViewModel(_telegramProxyManager, _settings);
        Telegram.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TelegramViewModel.IsRunning) or nameof(TelegramViewModel.State))
            {
                OnPropertyChanged(nameof(OverallStatusTitle));
                OnPropertyChanged(nameof(OverallStatusDescription));
            }
        };

        if (_settings.Current.TelegramProxy.AutoStartWithApp)
        {
            _ = Telegram.ToggleProxyAsync();
        }

        if (_settings.Current.RecentColors != null)
        {
            foreach (var rc in _settings.Current.RecentColors)
            {
                RecentColors.Add(rc);
            }
        }
        RecentColors.CollectionChanged += (_, _) =>
        {
            _settings.Current.RecentColors = RecentColors.ToList();
            _settings.Save();
        };

        ToggleUiThemeCommand = new RelayCommand(() => UiTheme = IsLightTheme ? "Dark" : "Light");
        SetUiThemeCommand = new RelayCommand(p => { if (p is string s) UiTheme = s; });
        SetAccentCommand = new RelayCommand(p => { if (p is string s) UiAccent = s; });
        UpdateAppearance();
        _themeDebounceTimer?.Stop();
        _waveDebounceTimer?.Stop();
        _accentDebounceTimer?.Stop();
        ApplyUiThemeResources();

        ReloadConfigs();
        _manager.SyncExistingServiceState(Configs);

        if (_manager.IsRunning)
        {
            _protectionState = ProtectionState.Connected;
            if (_manager.ActiveConfig != null)
            {
                _selectedConfig = _manager.ActiveConfig;
            }
        }

        SetAppThemeHexCommand = new RelayCommand(p => { if (p is string hex) AppThemeColorHex = hex; });
        SetWaveHexCommand = new RelayCommand(p => { if (p is string hex) WaveColorHex = hex; });
        SetAccentHexCommand = new RelayCommand(p => { if (p is string hex) AccentColorHex = hex; });

        _isWaveBlurEnabled = _settings.Current.IsWaveBlurEnabled;
        _waveBlurRadiusValue = _settings.Current.WaveBlurRadius > 0 ? _settings.Current.WaveBlurRadius : 16.0;
        ToggleWaveBlurCommand = new RelayCommand(() => IsWaveBlurEnabled = !IsWaveBlurEnabled);
        SetWaveBlurRadiusCommand = new RelayCommand(p =>
        {
            if (p != null && double.TryParse(p.ToString(), out var r))
            {
                WaveBlurRadiusValue = r;
                IsWaveBlurEnabled = true;
            }
        });

        SetWavePresetCommand = new RelayCommand(p => { if (p is string s) WavePreset = s; });
        SetMenuThemeCommand = new RelayCommand(t => { if (t is string s) MenuTheme = s; });
        SetMenuAccentCommand = new RelayCommand(a => { if (a is string s) MenuAccent = s; });
        SetFontChoiceCommand = new RelayCommand(f => { if (f is string s) FontChoice = s; });
        SetTextRenderingModeCommand = new RelayCommand(m => { if (m is string s) TextRenderingModeSetting = s; });

        _manager.Mode = _settings.Current.Mode;

        _manager.LogMessage += OnLogMessage;
        _manager.StateChanged += OnStateChanged;

        SwitchAppsTabCommand = new RelayCommand(param =>
        {
            if (param is string tab) AppsSubTab = tab;
        });

        SetStandaloneModeCommand = new RelayCommand(async () => await SwitchExecutionModeAsync(ExecutionMode.Standalone));
        SetServiceModeCommand = new RelayCommand(async () => await SwitchExecutionModeAsync(ExecutionMode.WindowsService));

        ToggleBenchmarkPauseCommand = new RelayCommand(() =>
        {
            if (IsBenchmarking)
            {
                IsBenchmarkPaused = !IsBenchmarkPaused;
                OnLogMessage(IsBenchmarkPaused ? "[⏸] Бенчмарк поставлен на паузу." : "[▶] Бенчмарк возобновлён.");
            }
        }, () => IsBenchmarking);

        TestUserDomainsCommand = new RelayCommand(async () => await RunUserDomainTestAsync(), () => !IsTestingUserDomains);
        CancelUserDomainTestCommand = new RelayCommand(() =>
        {
            _userDomainTestCts?.Cancel();
            UserDomainTestStatus = "Остановка проверки...";
        }, () => IsTestingUserDomains);

        CancelBenchmarkCommand = new RelayCommand(() =>
        {
            if (_benchmarkCts != null && !_benchmarkCts.IsCancellationRequested)
            {
                _benchmarkCts.Cancel();
                BenchmarkProgressText = "Остановка авто-теста...";
            }
        });

        SingleTestTargetCommand = new RelayCommand(async param =>
        {
            if (param is TestTarget t && !IsTesting && !IsBenchmarking)
            {
                await _diagnostics.TestTargetAsync(t);
                var validPings = TestTargets.Where(x => x.LatencyMs > 0).ToList();
                if (validPings.Any())
                {
                    PingSummaryText = $"{(int)validPings.Average(x => x.LatencyMs)} ms";
                }
            }
        });

        ApplyBenchmarkConfigCommand = new RelayCommand(async param =>
        {
            if (param is ZapretConfig cfg)
            {
                if (IsBenchmarking)
                {
                    _benchmarkSkipRestoreOnCancel = true;
                    _benchmarkCts?.Cancel();
                    if (_benchmarkTask != null)
                    {
                        try { await _benchmarkTask; } catch { }
                    }
                }

                SelectedConfig = cfg;
                _settings.Current.SelectedConfigId = cfg.Id;
                _settings.Save();

                ProtectionState = ProtectionState.Connecting;
                bool ok = await _manager.StartAsync(cfg);
                ProtectionState = ok ? ProtectionState.Connected : ProtectionState.Error;
                UpdateStatusProperties();
                OnLogMessage($"[✓] Применён пресет: {cfg.DisplayName}");
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1200);
                    await RunTestsAsync();
                });
            }
        });

        NavigateCommand = new RelayCommand(param =>
        {
            if (param is string v)
            {
                if (v == "Diagnostics" || v == "Test" || v == "Benchmark")
                {
                    CurrentView = "Diagnostics";
                    _ = RefreshNetworkAndTestsAsync();
                }
                else if (v == "Lists")
                {
                    CurrentView = "Lists";
                }
                else
                {
                    CurrentView = v;
                }
            }
        });

        BackToHomeCommand = new RelayCommand(() => CurrentView = "Home");

        TogglePowerCommand = new RelayCommand(async () => await TogglePowerAsync());
        RetryCommand = new RelayCommand(async () => await TogglePowerAsync());
        QuickTestCommand = new RelayCommand(() =>
        {
            CurrentView = "Diagnostics";
            _ = RunTestsAsync();
        });
        QuickGameFilterCommand = new RelayCommand(() => CurrentView = "GameFilter");
        QuickClearCacheCommand = new RelayCommand(async () => await ClearDiscordCacheInternalAsync());
        RunTestsCommand = new RelayCommand(() =>
        {
            _testTask = RunTestsAsync();
        }, () => !IsTesting && !IsBenchmarking);

        RunBenchmarkCommand = new RelayCommand(() =>
        {
            _benchmarkTask = RunBenchmarkAsync();
        }, () => !IsTesting && !IsBenchmarking);

        ApplyConfigCommand = new RelayCommand(async param =>
        {
            if (param is ZapretConfig cfg)
            {
                if (IsBenchmarking)
                {
                    _benchmarkSkipRestoreOnCancel = true;
                    _benchmarkCts?.Cancel();
                    if (_benchmarkTask != null)
                    {
                        try { await _benchmarkTask; } catch { }
                    }
                }

                SelectedConfig = cfg;
                _settings.Current.SelectedConfigId = cfg.Id;
                _settings.Save();

                if (IsRunning)
                {
                    ProtectionState = ProtectionState.Connecting;
                    bool ok = await _manager.StartAsync(cfg);
                    ProtectionState = ok ? ProtectionState.Connected : ProtectionState.Error;
                    UpdateStatusProperties();
                }
                CurrentView = "Home"; // Return to home on select
            }
        });

        SaveListCommand = new RelayCommand(async () => await SaveCurrentListAsync());
        AddDomainCommand = new RelayCommand(async () => await AddDomainAsync());
        ClearLogsCommand = new RelayCommand(() =>
        {
            while (_logBuffer.TryDequeue(out _)) { }
            Logs.Clear();
        });

        // Tools & Service Commands
        ApplyGameFilterCommand = new RelayCommand(async () =>
        {
            _tools.SaveGameFilter(GameFilterMode, GameFilterTcpRange, GameFilterUdpRange);
            LoadGameFilterState();
            OnLogMessage($"[✓] Игровой фильтр обновлен: {GameFilterStatus} (TCP: {GameFilterTcpRange}, UDP: {GameFilterUdpRange})");
            if (IsRunning && SelectedConfig != null)
            {
                ProtectionState = ProtectionState.Connecting;
                UpdateStatusProperties();
                bool ok = await _manager.StartAsync(SelectedConfig);
                ProtectionState = ok ? ProtectionState.Connected : ProtectionState.Error;
                UpdateStatusProperties();
            }
        });

        SetGameFilterModeCommand = new RelayCommand(async param =>
        {
            if (param is string m)
            {
                GameFilterMode = m;
                _tools.SaveGameFilter(GameFilterMode, GameFilterTcpRange, GameFilterUdpRange);
                LoadGameFilterState();
                OnLogMessage($"[✓] Режим игрового фильтра изменен на: {m}");
                if (IsRunning && SelectedConfig != null)
                {
                    ProtectionState = ProtectionState.Connecting;
                    UpdateStatusProperties();
                    bool ok = await _manager.StartAsync(SelectedConfig);
                    ProtectionState = ok ? ProtectionState.Connected : ProtectionState.Error;
                    UpdateStatusProperties();
                }
            }
        });

        SetIpsetModeCommand = new RelayCommand(async param =>
        {
            if (param is string m)
            {
                IsIpsetUpdating = true;
                bool ok = await _tools.SetIpsetModeAsync(m);
                IsIpsetUpdating = false;
                LoadIpsetState();
                OnLogMessage(ok ? $"[✓] Режим IPSet переключен на: {IpsetStatusDescription}" : "[!] Ошибка переключения IPSet.");
            }
        });

        UpdateIpsetListCommand = new RelayCommand(async () =>
        {
            IsIpsetUpdating = true;
            OnLogMessage("[i] Загрузка актуального списка ipset-all.txt из GitHub репозитория...");
            bool ok = await _tools.UpdateIpsetListAsync();
            IsIpsetUpdating = false;
            LoadIpsetState();
            OnLogMessage(ok ? "[✓] Список IPSet успешно обновлен из сети!" : "[!] Ошибка при загрузке IPSet из сети.");
        });

        ApplyDiscordFakeCommand = new RelayCommand(() =>
        {
            if (!string.IsNullOrEmpty(SelectedDiscordFake))
            {
                bool ok = _tools.SetActiveFake("ACTIVE_DISCORD_UDP.bin", SelectedDiscordFake);
                LoadFakesState();
                OnLogMessage(ok ? $"[✓] Активный фейк Discord UDP установлен: {SelectedDiscordFake}" : "[!] Ошибка установки фейка Discord UDP.");
            }
        });

        ApplyGameFakeCommand = new RelayCommand(() =>
        {
            if (!string.IsNullOrEmpty(SelectedGameFake))
            {
                bool ok = _tools.SetActiveFake("ACTIVE_GAME_UDP.bin", SelectedGameFake);
                LoadFakesState();
                OnLogMessage(ok ? $"[✓] Активный фейк Игра UDP установлен: {SelectedGameFake}" : "[!] Ошибка установки фейка Game UDP.");
            }
        });

        CheckUpdatesNowCommand = new RelayCommand(async () =>
        {
            IsCheckingUpdates = true;
            UpdateStatusMessage = "Проверка обновлений...";
            var (hasUpdate, latest, url, error) = await _tools.CheckForUpdatesAsync();
            IsCheckingUpdates = false;
            if (!string.IsNullOrEmpty(error))
            {
                UpdateStatusMessage = $"Не удалось проверить обновления: {error}";
                OnLogMessage($"[!] Ошибка проверки обновлений: {error}");
            }
            else if (hasUpdate)
            {
                UpdateStatusMessage = $"Доступна новая версия: v{latest}!";
                OnLogMessage($"[⚡] Доступно обновление: v{latest}. Ссылка: {url}");
            }
            else
            {
                UpdateStatusMessage = $"У вас установлена актуальная версия (v{_tools.CurrentZapretVersion})";
                OnLogMessage("[✓] Установлена последняя версия Zapret.");
            }
        });

        ClearDiscordCacheCommand = new RelayCommand(async () => await ClearDiscordCacheInternalAsync());

        CheckAppUpdateCommand = new RelayCommand(
            async () => await CheckAppUpdateAsync(),
            () => !IsCheckingAppUpdate && !IsAppUpdateDownloading);

        ApplyAppUpdateCommand = new RelayCommand(
            async () => await ApplyAppUpdateAsync(),
            () => HasAppUpdate && !string.IsNullOrWhiteSpace(AppUpdateDownloadUrl) && !IsCheckingAppUpdate && !IsAppUpdateDownloading);

        CheckConflictsCommand = new RelayCommand(() =>
        {
            DetectedConflicts.Clear();
            var list = _tools.CheckSystemConflicts();
            foreach (var c in list)
            {
                DetectedConflicts.Add(c);
            }

            if (list.Count == 0)
            {
                MaintenanceStatusMessage = "Конфликтующих служб и программ не обнаружено.";
                OnLogMessage("[✓] Диагностика системы: сторонних блокирующих программ не найдено.");
            }
            else
            {
                MaintenanceStatusMessage = $"Найдено {list.Count} конфликтующих программ!";
                OnLogMessage($"[!] Внимание: обнаружены программы, которые могут мешать работе: {string.Join(", ", list)}");
            }
        });

        foreach (var t in DiagnosticService.CreateDefaultTargets())
        {
            TestTargets.Add(t);
        }

        _ = Task.Run(() =>
        {
            WpfApp.Current?.Dispatcher.Invoke(() =>
            {
                LoadCurrentList();
                LoadGameFilterState();
                LoadIpsetState();
                LoadFakesState();
                LoadAutoUpdateState();
            });
        });

        _ = Task.Run(async () =>
        {
            var net = await _diagnostics.DetectNetworkInfoAsync();
            WpfApp.Current?.Dispatcher.Invoke(() =>
            {
                NetworkInfo.Ip = net.Ip;
                NetworkInfo.Isp = net.Isp;
                NetworkInfo.Location = net.Location;
                NetworkInfo.DpiStatus = net.DpiStatus;
                NetworkInfo.BadgeColor = net.BadgeColor;
            });
        });

        _uptimeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _uptimeTimer.Tick += OnTimerTick;
        _uptimeTimer.Start();

        _logFlushTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _logFlushTimer.Tick += (_, _) => FlushLogBuffer();
        _logFlushTimer.Start();

        _vpnWatcher.VpnStateChanged += (isVpnActive, vpnName) =>
        {
            WpfApp.Current?.Dispatcher.InvokeAsync(async () =>
            {
                if (!AutoPauseOnVpn || IsBenchmarking) return;

                if (isVpnActive)
                {
                    _activeVpnName = vpnName;
                    if (ProtectionState == ProtectionState.Connected || _manager.IsRunning)
                    {
                        _wasRunningBeforeVpn = true;
                        OnLogMessage($"[⏸] Обнаружен активный VPN ({vpnName}). Приостанавливаем Zapret во избежание конфликта трафика и ERR_QUIC...");
                        await _manager.StopAsync();
                        ProtectionState = ProtectionState.PausedByVpn;
                        UpdateStatusProperties();
                    }
                }
                else
                {
                    if (ProtectionState == ProtectionState.PausedByVpn && _wasRunningBeforeVpn && SelectedConfig != null)
                    {
                        _wasRunningBeforeVpn = false;
                        OnLogMessage("[▶] VPN отключен. Автоматически возобновляем работу Zapret...");
                        ProtectionState = ProtectionState.Connecting;
                        bool ok = await _manager.StartAsync(SelectedConfig);
                        ProtectionState = ok ? ProtectionState.Connected : ProtectionState.Error;
                        UpdateStatusProperties();
                    }
                }
            });
        };
        _vpnWatcher.Start();

        UpdateStatusProperties();

        string[] cmdArgs = Environment.GetCommandLineArgs();
        bool startedFromTray = cmdArgs.Contains("--tray", StringComparer.OrdinalIgnoreCase) ||
                               cmdArgs.Contains("-tray", StringComparer.OrdinalIgnoreCase);

        if ((_settings.Current.AutoStartProtectionWithApp || startedFromTray) && SelectedConfig != null)
        {
            if (_settings.Current.AutoPauseOnVpn && VpnWatcherService.DetectActiveVpn().IsActive)
            {
                ProtectionState = ProtectionState.PausedByVpn;
                _wasRunningBeforeVpn = true;
                OnLogMessage("[i] Запуск защиты отложен: обнаружен активный VPN.");
            }
            else
            {
                _ = TogglePowerAsync();
            }
        }
    }

    public void ReloadConfigs()
    {
        Configs.Clear();
        var loaded = _manager.LoadConfigs();
        foreach (var c in loaded)
        {
            Configs.Add(c);
        }

        // Restore selected config
        SelectedConfig = Configs.FirstOrDefault(c => c.Id == _settings.Current.SelectedConfigId)
            ?? Configs.FirstOrDefault(c => c.Id.Contains("ALT11", StringComparison.OrdinalIgnoreCase))
            ?? Configs.FirstOrDefault(c => c.Id.Contains("ALT", StringComparison.OrdinalIgnoreCase))
            ?? Configs.FirstOrDefault();

        ApplyConfigFilter();
    }

    public void ApplyConfigFilter()
    {
        FilteredConfigs.Clear();
        var query = Configs.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(SearchPresetText))
        {
            query = query.Where(c => c.DisplayName.Contains(SearchPresetText, StringComparison.OrdinalIgnoreCase) ||
                                     c.Description.Contains(SearchPresetText, StringComparison.OrdinalIgnoreCase));
        }

        if (SelectedFilterCategory != "Все")
        {
            query = query.Where(c => c.Category.Contains(SelectedFilterCategory, StringComparison.OrdinalIgnoreCase) ||
                                     c.DisplayName.Contains(SelectedFilterCategory, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var c in query)
        {
            FilteredConfigs.Add(c);
        }
    }

    public void LoadGameFilterState()
    {
        var (m, tcp, udp, st) = _tools.GetGameFilter();
        GameFilterMode = m;
        GameFilterTcpRange = tcp;
        GameFilterUdpRange = udp;
        GameFilterStatus = st;
        OnPropertyChanged(nameof(GameFilterBadgeColor));
    }

    public void LoadIpsetState()
    {
        IpsetStatus = _tools.GetIpsetStatus();
    }

    public void LoadFakesState()
    {
        AvailableFakes.Clear();
        foreach (var f in _tools.GetAvailableFakes())
        {
            AvailableFakes.Add(f);
        }

        CurrentDiscordFake = _tools.GetCurrentFakeName("ACTIVE_DISCORD_UDP.bin");
        CurrentGameFake = _tools.GetCurrentFakeName("ACTIVE_GAME_UDP.bin");

        SelectedDiscordFake = AvailableFakes.FirstOrDefault(f => f == CurrentDiscordFake) ?? AvailableFakes.FirstOrDefault();
        SelectedGameFake = AvailableFakes.FirstOrDefault(f => f == CurrentGameFake) ?? AvailableFakes.FirstOrDefault();
    }

    public void LoadAutoUpdateState()
    {
        AutoUpdateCheckEnabled = _tools.IsAutoUpdateCheckEnabled();
    }

    public async Task SwitchExecutionModeAsync(ExecutionMode mode)
    {
        if (_manager.Mode == mode || IsBusy) return;
        IsBusy = true;
        try
        {
            bool ok = await _manager.SwitchModeAsync(mode, SelectedConfig);
            _settings.Current.Mode = mode;
            _settings.Save();
            OnPropertyChanged(nameof(IsStandaloneMode));
            OnPropertyChanged(nameof(IsServiceMode));
            OnPropertyChanged(nameof(CurrentModeName));
            UpdateStatusProperties();
        }
        catch (Exception ex)
        {
            OnLogMessage($"[!] Ошибка переключения режима: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task TogglePowerAsync()
    {
        if (ProtectionState == ProtectionState.Connecting)
        {
            _powerCts?.Cancel();
            _powerCts?.Dispose();
            _powerCts = null;
            try { await _manager.StopAsync(); } catch { }
            ProtectionState = ProtectionState.Disconnected;
            IsBusy = false;
            UpdateStatusProperties();
            return;
        }

        if (IsBusy) return;
        IsBusy = true;
        _errorMessage = string.Empty;

        if (ProtectionState == ProtectionState.Connected || ProtectionState == ProtectionState.PausedByVpn)
        {
            _wasRunningBeforeVpn = false;
            ProtectionState = ProtectionState.Connecting;
            try
            {
                await _manager.StopAsync();
                ProtectionState = ProtectionState.Disconnected;
            }
            catch (Exception ex)
            {
                _errorMessage = ex.Message;
                ProtectionState = ProtectionState.Error;
            }
            finally
            {
                IsBusy = false;
                UpdateStatusProperties();
            }
            return;
        }

        // Включение защиты или повтор при ошибке
        ProtectionState = ProtectionState.Connecting;
        _powerCts?.Cancel();
        _powerCts?.Dispose();
        _powerCts = new CancellationTokenSource();
        var ct = _powerCts.Token;

        try
        {
            if (SelectedConfig == null)
            {
                SelectedConfig = Configs.FirstOrDefault();
            }

            if (SelectedConfig != null)
            {
                bool ok = await _manager.StartAsync(SelectedConfig, ct);
                if (!ok)
                {
                    _errorMessage = _manager.LastError ?? "Не удалось запустить обход DPI.";
                    ProtectionState = ProtectionState.Error;
                }
                else
                {
                    ProtectionState = ProtectionState.Connected;
                    _ = Task.Run(async () =>
                    {
                        try { await Task.Delay(1200, ct); } catch { return; }
                        await RunTestsAsync();
                    }, ct);
                }
            }
            else
            {
                _errorMessage = "Не выбран активный пресет.";
                ProtectionState = ProtectionState.Error;
            }
        }
        catch (OperationCanceledException)
        {
            ProtectionState = ProtectionState.Disconnected;
        }
        catch (Exception ex)
        {
            _errorMessage = $"Ошибка: {ex.Message}";
            ProtectionState = ProtectionState.Error;
        }
        finally
        {
            IsBusy = false;
            UpdateStatusProperties();
        }
    }

    public async Task RefreshNetworkAndTestsAsync()
    {
        _ = Task.Run(async () =>
        {
            var net = await _diagnostics.DetectNetworkInfoAsync();
            WpfApp.Current?.Dispatcher.Invoke(() =>
            {
                NetworkInfo.Ip = net.Ip;
                NetworkInfo.Isp = net.Isp;
                NetworkInfo.Location = net.Location;
                NetworkInfo.DpiStatus = net.DpiStatus;
                NetworkInfo.BadgeColor = net.BadgeColor;
            });
        });

        await RunTestsAsync();
    }

    public async Task RunTestsAsync()
    {
        if (IsTesting || IsBenchmarking) return;
        IsTesting = true;

        try
        {
            _testCts?.Cancel();
            _testCts?.Dispose();
            _testCts = new CancellationTokenSource();

            await _diagnostics.TestAllAsync(TestTargets, _testCts.Token);

            var validPings = TestTargets.Where(t => t.LatencyMs > 0).ToList();
            if (validPings.Any())
            {
                PingSummaryText = $"{(int)validPings.Average(t => t.LatencyMs)} ms";
            }
            else
            {
                PingSummaryText = "Нет ответа";
            }
        }
        catch { }
        finally
        {
            IsTesting = false;
        }
    }

    public async Task RunBenchmarkAsync()
    {
        if (IsBenchmarking || IsTesting) return;
        IsBenchmarking = true;
        IsBenchmarkPaused = false;
        _benchmarkSkipRestoreOnCancel = false;
        BenchmarkResults.Clear();
        TopRecommendedResult = null;
        BenchmarkProgressValue = 0;

        var previousConfig = SelectedConfig;
        bool wasRunning = IsRunning;

        try
        {
            _benchmarkCts?.Cancel();
            _benchmarkCts?.Dispose();
            _benchmarkCts = new CancellationTokenSource();
            var ct = _benchmarkCts.Token;

            // 1. Measure baseline probe without Zapret
            BenchmarkProgressText = "Замер базовой доступности сети (без Zapret)...";
            if (wasRunning)
            {
                await _manager.StopAsync();
                await Task.Delay(500, ct);
            }

            int baseline = await _diagnostics.RunBaselineProbeAsync(ct);
            OnLogMessage($"[i] Базовая доступность сети без Zapret: {baseline}/8 узлов.");

            // 2. Test ALL available configs
            var testList = Configs.ToList();
            int total = testList.Count;
            int index = 0;

            foreach (var cfg in testList)
            {
                if (ct.IsCancellationRequested) break;

                while (IsBenchmarkPaused && !ct.IsCancellationRequested)
                {
                    BenchmarkProgressText = $"Тестирование на паузе ({index}/{total})...";
                    await Task.Delay(250, ct);
                }

                if (ct.IsCancellationRequested) break;

                index++;
                BenchmarkProgressValue = ((double)(index - 1) / Math.Max(1, total)) * 100.0;
                BenchmarkProgressText = $"Без Zapret: {baseline}/8 · Проверка [{cfg.DisplayName}] ({index}/{total})...";

                var liveResult = new BenchmarkResult
                {
                    Config = cfg,
                    Status = "⏳ Проверяется...",
                    BadgeColor = "#38BDF8",
                    Rank = BenchmarkResults.Count + 1,
                    IsActive = (SelectedConfig != null && SelectedConfig.Id == cfg.Id && IsRunning)
                };

                WpfApp.Current?.Dispatcher.Invoke(() => BenchmarkResults.Add(liveResult));

                var res = await _diagnostics.QuickBenchmarkConfigAsync(
                    _manager,
                    cfg,
                    onStepUpdated: stepResult =>
                    {
                        WpfApp.Current?.Dispatcher.Invoke(() =>
                        {
                            liveResult.DiscordVoiceStatus = stepResult.DiscordVoiceStatus;
                            liveResult.DiscordVoiceOk = stepResult.DiscordVoiceOk;
                            liveResult.DiscordAppStatus = stepResult.DiscordAppStatus;
                            liveResult.DiscordAppOk = stepResult.DiscordAppOk;
                            liveResult.YouTubeStreamStatus = stepResult.YouTubeStreamStatus;
                            liveResult.YouTubeStreamOk = stepResult.YouTubeStreamOk;
                            liveResult.YouTubeWebStatus = stepResult.YouTubeWebStatus;
                            liveResult.YouTubeWebOk = stepResult.YouTubeWebOk;
                            liveResult.SteamStatus = stepResult.SteamStatus;
                            liveResult.SteamOk = stepResult.SteamOk;
                            liveResult.TelegramStatus = stepResult.TelegramStatus;
                            liveResult.TelegramOk = stepResult.TelegramOk;
                            liveResult.GoogleStatus = stepResult.GoogleStatus;
                            liveResult.GoogleOk = stepResult.GoogleOk;
                            liveResult.CloudflareStatus = stepResult.CloudflareStatus;
                            liveResult.CloudflareOk = stepResult.CloudflareOk;
                            liveResult.Status = stepResult.Status;
                            liveResult.BadgeColor = stepResult.BadgeColor;
                            liveResult.SuccessPercent = stepResult.SuccessPercent;
                            liveResult.AvgLatencyMs = stepResult.AvgLatencyMs;
                            BenchmarkProgressText = $"Без Zapret: {baseline}/8 · ({index}/{total}) [{cfg.DisplayName}]: {stepResult.SummaryText}";
                        });
                    },
                    ct);

                if (ct.IsCancellationRequested) break;

                WpfApp.Current?.Dispatcher.Invoke(() =>
                {
                    liveResult.IsActive = (SelectedConfig != null && SelectedConfig.Id == res.Config.Id && IsRunning);

                    // Re-sort live so best config is always on top
                    var sorted = BenchmarkResults
                        .OrderByDescending(r => (r.DiscordVoiceOk ? 3 : 0) + (r.YouTubeStreamOk ? 3 : 0) + (r.DiscordAppOk ? 2 : 0) + (r.YouTubeWebOk ? 1 : 0) + (r.SteamOk ? 1 : 0) + (r.TelegramOk ? 1 : 0) + (r.GoogleOk ? 1 : 0))
                        .ThenByDescending(r => r.SuccessPercent)
                        .ThenBy(r => r.AvgLatencyMs <= 0 ? 9999 : r.AvgLatencyMs)
                        .ToList();

                    BenchmarkResults.Clear();
                    int rank = 1;
                    foreach (var r in sorted)
                    {
                        r.Rank = rank++;
                        r.IsActive = (SelectedConfig != null && SelectedConfig.Id == r.Config.Id && IsRunning);
                        BenchmarkResults.Add(r);
                    }

                    var candidateBest = BenchmarkResults.FirstOrDefault(r =>
                        r.SuccessPercent >= 50 && (r.DiscordVoiceOk || r.DiscordAppOk || r.YouTubeStreamOk || r.YouTubeWebOk));
                    if (candidateBest != null)
                    {
                        foreach (var r in BenchmarkResults) r.IsRecommended = (r == candidateBest);
                        TopRecommendedResult = candidateBest;
                    }
                });
            }

            if (ct.IsCancellationRequested)
            {
                BenchmarkProgressText = "Тестирование остановлено пользователем.";
                if (!_benchmarkSkipRestoreOnCancel)
                {
                    if (wasRunning && previousConfig != null)
                    {
                        await _manager.StartAsync(previousConfig);
                    }
                    else
                    {
                        await _manager.StopAsync();
                    }
                }
            }
            else if (BenchmarkResults.Count > 0)
            {
                BenchmarkProgressValue = 100.0;

                var best = BenchmarkResults.FirstOrDefault(r =>
                    r.SuccessPercent >= 50 && (r.DiscordVoiceOk || r.DiscordAppOk || r.YouTubeStreamOk || r.YouTubeWebOk));

                if (best != null)
                {
                    foreach (var r in BenchmarkResults) r.IsRecommended = (r == best);
                    TopRecommendedResult = best;
                    SelectedConfig = best.Config;
                    bool ok = await _manager.StartAsync(best.Config);
                    ProtectionState = ok ? ProtectionState.Connected : ProtectionState.Error;
                    UpdateStatusProperties();
                    if (ok)
                    {
                        BenchmarkProgressText = $"✓ Лучший результат: {best.Config.DisplayName} ({best.Status}, {best.AvgLatencyMs} мс · без Zapret было {baseline}/8)";
                        OnLogMessage($"[⭐] Авто-тест завершен! Лучший результат ({testList.Count} проверено, без Zapret было {baseline}/8): {best.Config.DisplayName}");
                    }
                    else
                    {
                        BenchmarkProgressText = $"[!] Не удалось запустить {best.Config.DisplayName}";
                        OnLogMessage($"[!] Ошибка запуска рекомендуемого пресета {best.Config.DisplayName}");
                    }
                }
                else
                {
                    TopRecommendedResult = null;
                    BenchmarkProgressText = $"Тестирование завершено. Ни один из проверенных пресетов не показал улучшений (без Zapret: {baseline}/8).";
                    OnLogMessage($"[!] Ни один пресет не показал существенного улучшения над базовой сетью ({baseline}/8). Возможно, провайдер блокирует трафик глубже.");
                    if (wasRunning && previousConfig != null)
                    {
                        bool ok = await _manager.StartAsync(previousConfig);
                        ProtectionState = ok ? ProtectionState.Connected : ProtectionState.Error;
                        UpdateStatusProperties();
                    }
                    else
                    {
                        await _manager.StopAsync();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            BenchmarkProgressText = "Тестирование остановлено пользователем.";
            if (!_benchmarkSkipRestoreOnCancel)
            {
                if (wasRunning && previousConfig != null)
                {
                    bool ok = await _manager.StartAsync(previousConfig);
                    ProtectionState = ok ? ProtectionState.Connected : ProtectionState.Error;
                    UpdateStatusProperties();
                }
            }
        }
        catch (Exception ex)
        {
            BenchmarkProgressText = $"Ошибка: {ex.Message}";
        }
        finally
        {
            IsBenchmarking = false;
            IsBenchmarkPaused = false;
            UpdateStatusProperties();
        }
    }

    public async Task CheckAppUpdateAsync()
    {
        _appUpdateCts?.Cancel();
        _appUpdateCts?.Dispose();
        _appUpdateCts = new CancellationTokenSource();
        var ct = _appUpdateCts.Token;

        IsCheckingAppUpdate = true;
        HasAppUpdate = false;
        AppUpdateProgressPercent = 0;
        AppUpdateStatusMessage = "Проверяем наличие новой версии на GitHub...";

        try
        {
            var info = await _appUpdateService.CheckForUpdateAsync(
                AppUpdateGitHubOwner,
                AppUpdateGitHubRepo,
                ct);

            if (!string.IsNullOrWhiteSpace(info.ErrorMessage))
            {
                AppUpdateStatusMessage = info.ErrorMessage;
                OnLogMessage($"[AppUpdate] {info.ErrorMessage}");
                return;
            }

            if (info.UpdateAvailable && !string.IsNullOrWhiteSpace(info.DownloadUrl))
            {
                HasAppUpdate = true;
                LatestAppVersion = info.LatestVersion ?? string.Empty;
                AppUpdateDownloadUrl = info.DownloadUrl;
                AppUpdateChangelog = info.ReleaseNotes ?? "Описание изменений отсутствует.";
                AppUpdatePublishedDate = info.PublishedAt.HasValue
                    ? info.PublishedAt.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
                    : string.Empty;

                var sizeSuffix = info.AssetSizeBytes is > 0
                    ? $" ({info.AssetSizeBytes.Value / 1024d / 1024d:F1} МБ)"
                    : string.Empty;

                AppUpdateStatusMessage = $"Доступна новая версия v{LatestAppVersion}{sizeSuffix}";
                OnLogMessage($"[AppUpdate] Найдено обновление: v{CurrentAppVersion} -> v{LatestAppVersion}");
            }
            else
            {
                HasAppUpdate = false;
                LatestAppVersion = info.LatestVersion ?? CurrentAppVersion;
                AppUpdateDownloadUrl = string.Empty;
                AppUpdateChangelog = string.Empty;
                AppUpdatePublishedDate = string.Empty;
                AppUpdateStatusMessage = $"Установлена последняя версия (v{CurrentAppVersion}).";
                OnLogMessage($"[AppUpdate] Обновления не требуются (текущая v{CurrentAppVersion}).");
            }
        }
        catch (OperationCanceledException)
        {
            AppUpdateStatusMessage = "Проверка обновлений отменена.";
        }
        catch (Exception ex)
        {
            AppUpdateStatusMessage = $"Ошибка проверки обновлений: {ex.Message}";
            OnLogMessage($"[AppUpdate] Исключение при проверке: {ex.Message}");
        }
        finally
        {
            IsCheckingAppUpdate = false;
        }
    }

    public async Task ApplyAppUpdateAsync()
    {
        if (string.IsNullOrWhiteSpace(AppUpdateDownloadUrl))
            return;

        _appUpdateCts?.Cancel();
        _appUpdateCts?.Dispose();
        _appUpdateCts = new CancellationTokenSource();
        var ct = _appUpdateCts.Token;

        IsAppUpdateDownloading = true;
        AppUpdateProgressPercent = 0;
        AppUpdateStatusMessage = $"Скачивание ZapretDesktop v{LatestAppVersion}...";

        var updateDir = Path.Combine(Path.GetTempPath(), "ZapretDesktop_Update");
        var downloadedExePath = Path.Combine(updateDir, "ZapretDesktop_new.exe");

        try
        {
            var progress = new Progress<double>(percent =>
            {
                WpfApp.Current?.Dispatcher?.InvokeAsync(() =>
                {
                    AppUpdateProgressPercent = percent;
                    AppUpdateStatusMessage = $"Скачивание v{LatestAppVersion}: {percent:F0}%";
                });
            });

            await _appUpdateService.DownloadUpdateAsync(
                AppUpdateDownloadUrl,
                downloadedExePath,
                progress,
                ct);

            AppUpdateStatusMessage = "Подготовка к установке и перезапуску...";
            OnLogMessage($"[AppUpdate] Файл загружен в {downloadedExePath}. Запускаем скрипт обновления.");

            var started = _appUpdateService.ApplyUpdateAndRestart(downloadedExePath);
            if (!started)
            {
                AppUpdateStatusMessage = "Установка отменена пользователем (отказ UAC).";
                OnLogMessage("[AppUpdate] Пользователь отменил повышение прав UAC.");
                return;
            }

            await ShutdownAsync();

            await WpfApp.Current.Dispatcher.InvokeAsync(() =>
            {
                WpfApp.Current.Shutdown();
            });
        }
        catch (OperationCanceledException)
        {
            AppUpdateStatusMessage = "Загрузка обновления отменена.";
            OnLogMessage("[AppUpdate] Загрузка отменена.");
        }
        catch (Exception ex)
        {
            AppUpdateStatusMessage = $"Ошибка установки обновления: {ex.Message}";
            OnLogMessage($"[AppUpdate] Ошибка скачивания/установки: {ex.Message}");
        }
        finally
        {
            IsAppUpdateDownloading = false;
        }
    }

    private async Task ClearDiscordCacheInternalAsync()
    {
        MaintenanceStatusMessage = "Закрытие Discord и очистка кэша...";
        var (killed, cleaned) = await Task.Run(() => _tools.ClearDiscordCache());
        if (killed > 0)
        {
            MaintenanceStatusMessage = $"Закрыто {killed} процессов Discord. Очищено {cleaned} папок кэша (Cache, GPUCache, Code Cache).";
        }
        else
        {
            MaintenanceStatusMessage = $"Discord не был запущен. Очищено {cleaned} папок кэша (Cache, GPUCache, Code Cache).";
        }
        OnLogMessage($"[✓] {MaintenanceStatusMessage}");
    }

    private bool HasUnsavedListChanges()
    {
        string current = (_listEditorText ?? string.Empty).Replace("\r\n", "\n").TrimEnd();
        string orig = (_originalListText ?? string.Empty).Replace("\r\n", "\n").TrimEnd();
        return !string.Equals(current, orig, StringComparison.Ordinal);
    }

    private void LoadCurrentList()
    {
        _currentlyLoadedListFile = SelectedListFile;
        _originalListText = _listManager.GetListContent(SelectedListFile);
        ListEditorText = _originalListText;
    }

    private async Task SaveCurrentListAsync()
    {
        bool ok = await _listManager.SaveListContentAsync(_currentlyLoadedListFile, ListEditorText);
        if (ok)
        {
            _originalListText = ListEditorText;
            OnLogMessage($"[✓] Список {_currentlyLoadedListFile} сохранен.");
        }
        else
        {
            string err = _listManager.LastError ?? "Неизвестная ошибка";
            System.Windows.MessageBox.Show(
                $"Ошибка при сохранении списка {_currentlyLoadedListFile}:\n{err}",
                "Ошибка сохранения",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
            OnLogMessage($"[!] Ошибка при сохранении списка {_currentlyLoadedListFile}: {err}");
        }
    }

    private async Task AddDomainAsync()
    {
        if (string.IsNullOrWhiteSpace(NewDomainInput)) return;
        string clean = ListManager.NormalizeDomain(NewDomainInput);
        if (string.IsNullOrWhiteSpace(clean)) return;

        if (HasUnsavedListChanges())
        {
            // Do NOT overwrite user's unsaved edits from disk!
            if (ListManager.ContainsDomainEntry(ListEditorText, clean))
            {
                OnLogMessage($"[i] Домен '{clean}' уже есть в текущем редакторе списка.");
                NewDomainInput = string.Empty;
                return;
            }

            string separator = (ListEditorText.Length == 0 || ListEditorText.EndsWith("\n") || ListEditorText.EndsWith("\r"))
                ? string.Empty : Environment.NewLine;
            ListEditorText = $"{ListEditorText}{separator}{clean}{Environment.NewLine}";
            NewDomainInput = string.Empty;
            OnLogMessage($"[+] Домен '{clean}' добавлен в редактор списка {_currentlyLoadedListFile} (нажмите Сохранить).");
            return;
        }

        bool ok = await _listManager.AppendDomainAsync(_currentlyLoadedListFile, clean);
        if (ok)
        {
            OnLogMessage($"[+] Домен '{clean}' добавлен в {_currentlyLoadedListFile}.");
            NewDomainInput = string.Empty;
            LoadCurrentList();
        }
        else
        {
            string err = _listManager.LastError ?? "Неизвестная ошибка";
            System.Windows.MessageBox.Show(
                $"Ошибка при добавлении домена:\n{err}",
                "Ошибка добавления",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
    }

    public async Task RunUserDomainTestAsync()
    {
        if (IsTestingUserDomains) return;
        IsTestingUserDomains = true;
        UserDomainTestResults.Clear();
        OnPropertyChanged(nameof(HasUserDomainTestResults));
        UserDomainTestStatus = "Чтение списка доменов...";

        try
        {
            _userDomainTestCts?.Cancel();
            _userDomainTestCts?.Dispose();
            _userDomainTestCts = new CancellationTokenSource();
            var ct = _userDomainTestCts.Token;

            string listFileName = "list-general-user.txt";
            string content = (_selectedListFile == listFileName && !string.IsNullOrWhiteSpace(ListEditorText))
                ? ListEditorText
                : _listManager.GetListContent(listFileName);

            if (string.IsNullOrWhiteSpace(content))
            {
                var generalPath = Path.Combine(_manager.ListsPath, listFileName);
                if (File.Exists(generalPath))
                {
                    content = File.ReadAllText(generalPath);
                }
            }

            var lines = content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            UserDomainTestStatus = $"Проверка доменов (0/{lines.Length})...";

            var tested = await _diagnostics.TestUserDomainsAsync(
                lines,
                onDomainTested: target =>
                {
                    WpfApp.Current?.Dispatcher?.InvokeAsync(() =>
                    {
                        if (!UserDomainTestResults.Contains(target))
                        {
                            UserDomainTestResults.Add(target);
                            OnPropertyChanged(nameof(HasUserDomainTestResults));
                        }
                        int ok = UserDomainTestResults.Count(t => t.LatencyMs > 0);
                        int count = UserDomainTestResults.Count;
                        UserDomainTestStatus = $"Проверено: {count} · Доступно: {ok}";
                    });
                },
                ct: ct);

            int accessible = UserDomainTestResults.Count(t => t.LatencyMs > 0);
            UserDomainTestStatus = $"Готово! Доступно: {accessible} из {UserDomainTestResults.Count}";
            OnLogMessage($"[✓] Проверка доменов списка завершена: {accessible}/{UserDomainTestResults.Count} доступно.");
        }
        catch (OperationCanceledException)
        {
            UserDomainTestStatus = "Проверка остановлена пользователем.";
        }
        catch (Exception ex)
        {
            UserDomainTestStatus = $"Ошибка: {ex.Message}";
        }
        finally
        {
            IsTestingUserDomains = false;
            OnPropertyChanged(nameof(HasUserDomainTestResults));
        }
    }

    private bool _isTimerBusy;
    private void OnTimerTick(object? sender, EventArgs e)
    {
        bool isActivelyRunning = IsConnected || _manager.IsRunning;
        if (!isActivelyRunning)
        {
            UptimeText = "00:00:00";
            MemoryText = "0 MB";
            _cachedMemoryStr = "0 MB";
            _metricsTickCounter = 0;
            OnPropertyChanged(nameof(UptimeDisplay));
            OnPropertyChanged(nameof(MemoryDisplay));
            OnPropertyChanged(nameof(PingDisplay));
            return;
        }

        if (_isTimerBusy) return;
        _isTimerBusy = true;

        Task.Run(() =>
        {
            try
            {
                var up = _manager.Uptime;
                string uptimeStr = $"{(int)up.TotalHours:D2}:{up.Minutes:D2}:{up.Seconds:D2}";

                _metricsTickCounter++;
                string memoryStr = _cachedMemoryStr;
                // Query process list and memory at most once every 3 seconds
                if (_metricsTickCounter % 3 == 1 || _cachedMemoryStr == "0 MB")
                {
                    long memBytes = _manager.MemoryUsageBytes;
                    double memMb = memBytes / (1024.0 * 1024.0);
                    memoryStr = memMb >= 0.1 ? $"{memMb:F1} MB" : (memBytes > 0 ? "< 1 MB" : "0 MB");
                    _cachedMemoryStr = memoryStr;
                }

                WpfApp.Current?.Dispatcher.BeginInvoke(() =>
                {
                    UptimeText = uptimeStr;
                    MemoryText = memoryStr;
                    OnPropertyChanged(nameof(UptimeDisplay));
                    OnPropertyChanged(nameof(MemoryDisplay));
                    OnPropertyChanged(nameof(PingDisplay));
                });
            }
            catch { }
            finally
            {
                _isTimerBusy = false;
            }
        });
    }

    public void PauseTimers()
    {
        _uptimeTimer?.Stop();
        _logFlushTimer?.Stop();
        Telegram?.PauseTimers();
    }

    public void ResumeTimers()
    {
        _uptimeTimer?.Start();
        _logFlushTimer?.Start();
        Telegram?.ResumeTimers();
    }

    private void OnStateChanged(bool running)
    {
        WpfApp.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (running)
            {
                if (ProtectionState != ProtectionState.Connected)
                    ProtectionState = ProtectionState.Connected;
            }
            else
            {
                if (ProtectionState != ProtectionState.PausedByVpn && ProtectionState != ProtectionState.Error)
                    ProtectionState = ProtectionState.Disconnected;
            }
            UpdateStatusProperties();
        });
    }

    private void OnLogMessage(string msg)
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
            Logs.Insert(0, batch[i]);
        }

        while (Logs.Count > 1000)
        {
            Logs.RemoveAt(Logs.Count - 1);
        }
    }

    public void UpdateStatusProperties()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusDescription));
        OnPropertyChanged(nameof(StatusColor));
        OnPropertyChanged(nameof(StatusGlowColor));
        OnPropertyChanged(nameof(AmbientColor));
        OnPropertyChanged(nameof(AmbientIntensity));
        OnPropertyChanged(nameof(SceneMode));
        OnPropertyChanged(nameof(PowerActionText));
        OnPropertyChanged(nameof(PowerButtonText));
        OnPropertyChanged(nameof(CurrentModeName));
        OnPropertyChanged(nameof(IsStandaloneMode));
        OnPropertyChanged(nameof(IsServiceMode));

        OnPropertyChanged(nameof(WaveCoreColor));
        OnPropertyChanged(nameof(WaveCyanColor));
        OnPropertyChanged(nameof(WaveBlueColor));
        OnPropertyChanged(nameof(WaveGlowColor));
        OnPropertyChanged(nameof(WaveOpacity));
        OnPropertyChanged(nameof(UptimeDisplay));
        OnPropertyChanged(nameof(MemoryDisplay));
        OnPropertyChanged(nameof(PingDisplay));

        foreach (var r in BenchmarkResults)
        {
            r.IsActive = (SelectedConfig != null && SelectedConfig.Id == r.Config.Id && IsRunning);
        }
    }

    public async Task ShutdownAsync()
    {
        PauseTimers();
        _vpnWatcher?.Stop();
        try { _powerCts?.Cancel(); _powerCts?.Dispose(); } catch { }
        try { _testCts?.Cancel(); _testCts?.Dispose(); } catch { }
        try { _benchmarkCts?.Cancel(); _benchmarkCts?.Dispose(); } catch { }
        try { _userDomainTestCts?.Cancel(); _userDomainTestCts?.Dispose(); } catch { }

        if (_manager.IsRunning && _manager.Mode == ExecutionMode.Standalone)
        {
            try { await _manager.StopAsync(); } catch { }
        }

        if (Telegram.IsRunning)
        {
            try { await Telegram.Manager.StopAsync(); } catch { }
        }
    }

    public void Cleanup()
    {
        try { _appUpdateCts?.Cancel(); _appUpdateCts?.Dispose(); } catch { }
        try { _appUpdateService.Dispose(); } catch { }
        try { _themeDebounceTimer?.Stop(); } catch { }
        try { _waveDebounceTimer?.Stop(); } catch { }
        try { _accentDebounceTimer?.Stop(); } catch { }
        try { _telegramProxyManager.Dispose(); } catch { }
        try { _vpnWatcher.Dispose(); } catch { }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
