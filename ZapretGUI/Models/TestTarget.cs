using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ZapretGUI.Models;

public class TestTarget : INotifyPropertyChanged
{
    private string _icon = "🌐";
    private string _iconGeometry = "M 12 2 A 10 10 0 1 0 12 22 A 10 10 0 1 0 12 2 Z";
    private string _iconColor = "#38BDF8";
    private string _iconBgColor = "#2038BDF8";
    private string _name = string.Empty;
    private string _url = string.Empty;
    private string _secondaryUrl = string.Empty;
    private string _endpointDisplay = string.Empty;
    private string _category = "General";
    private string _status = "Ожидание";
    private int _latencyMs = -1;
    private string _details = "—";
    private string _badgeColor = "#9B9893";
    private bool _isTesting = false;

    public string Icon
    {
        get => _icon;
        set => SetField(ref _icon, value);
    }

    public string IconGeometry
    {
        get => _iconGeometry;
        set => SetField(ref _iconGeometry, value);
    }

    public string IconColor
    {
        get => _iconColor;
        set => SetField(ref _iconColor, value);
    }

    public string IconBgColor
    {
        get => _iconBgColor;
        set => SetField(ref _iconBgColor, value);
    }

    public string Name
    {
        get => _name;
        set => SetField(ref _name, value);
    }

    public string Url
    {
        get => _url;
        set => SetField(ref _url, value);
    }

    public string SecondaryUrl
    {
        get => _secondaryUrl;
        set => SetField(ref _secondaryUrl, value);
    }

    public string EndpointDisplay
    {
        get => _endpointDisplay;
        set => SetField(ref _endpointDisplay, value);
    }

    public string Category
    {
        get => _category;
        set => SetField(ref _category, value);
    }

    public string Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    public int LatencyMs
    {
        get => _latencyMs;
        set => SetField(ref _latencyMs, value);
    }

    public string Details
    {
        get => _details;
        set => SetField(ref _details, value);
    }

    public string BadgeColor
    {
        get => _badgeColor;
        set => SetField(ref _badgeColor, value);
    }

    public bool IsTesting
    {
        get => _isTesting;
        set => SetField(ref _isTesting, value);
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

public class BenchmarkResult : INotifyPropertyChanged
{
    private int _rank;
    private ZapretConfig _config = new();
    private int _avgLatencyMs = -1;
    private int _successPercent = 0;
    private string _status = "Ожидание";
    private string _badgeColor = "#9B9893";
    private bool _isRecommended = false;
    private bool _isActive = false;

    // Per-service metrics (8 distinct services)
    private string _discordVoiceStatus = "—";
    private bool _discordVoiceOk = false;
    private string _discordAppStatus = "—";
    private bool _discordAppOk = false;
    private string _youtubeStreamStatus = "—";
    private bool _youtubeStreamOk = false;
    private string _youtubeWebStatus = "—";
    private bool _youtubeWebOk = false;
    private string _steamStatus = "—";
    private bool _steamOk = false;
    private string _telegramStatus = "—";
    private bool _telegramOk = false;
    private string _googleStatus = "—";
    private bool _googleOk = false;
    private string _cloudflareStatus = "—";
    private bool _cloudflareOk = false;

    public int Rank
    {
        get => _rank;
        set => SetField(ref _rank, value);
    }

    public ZapretConfig Config
    {
        get => _config;
        set => SetField(ref _config, value);
    }

    public int AvgLatencyMs
    {
        get => _avgLatencyMs;
        set => SetField(ref _avgLatencyMs, value);
    }

    public int SuccessPercent
    {
        get => _successPercent;
        set => SetField(ref _successPercent, value);
    }

    public string Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    public string BadgeColor
    {
        get => _badgeColor;
        set => SetField(ref _badgeColor, value);
    }

    public bool IsRecommended
    {
        get => _isRecommended;
        set => SetField(ref _isRecommended, value);
    }

    public bool IsActive
    {
        get => _isActive;
        set => SetField(ref _isActive, value);
    }

    public string DiscordVoiceStatus
    {
        get => _discordVoiceStatus;
        set
        {
            if (SetField(ref _discordVoiceStatus, value))
                OnPropertyChanged(nameof(SummaryText));
        }
    }

    public bool DiscordVoiceOk
    {
        get => _discordVoiceOk;
        set => SetField(ref _discordVoiceOk, value);
    }

    public string DiscordAppStatus
    {
        get => _discordAppStatus;
        set
        {
            if (SetField(ref _discordAppStatus, value))
                OnPropertyChanged(nameof(SummaryText));
        }
    }

    public bool DiscordAppOk
    {
        get => _discordAppOk;
        set => SetField(ref _discordAppOk, value);
    }

    public string YouTubeStreamStatus
    {
        get => _youtubeStreamStatus;
        set
        {
            if (SetField(ref _youtubeStreamStatus, value))
                OnPropertyChanged(nameof(SummaryText));
        }
    }

    public bool YouTubeStreamOk
    {
        get => _youtubeStreamOk;
        set => SetField(ref _youtubeStreamOk, value);
    }

    public string YouTubeWebStatus
    {
        get => _youtubeWebStatus;
        set
        {
            if (SetField(ref _youtubeWebStatus, value))
                OnPropertyChanged(nameof(SummaryText));
        }
    }

    public bool YouTubeWebOk
    {
        get => _youtubeWebOk;
        set => SetField(ref _youtubeWebOk, value);
    }

    public string SteamStatus
    {
        get => _steamStatus;
        set
        {
            if (SetField(ref _steamStatus, value))
                OnPropertyChanged(nameof(SummaryText));
        }
    }

    public bool SteamOk
    {
        get => _steamOk;
        set => SetField(ref _steamOk, value);
    }

    public string TelegramStatus
    {
        get => _telegramStatus;
        set
        {
            if (SetField(ref _telegramStatus, value))
                OnPropertyChanged(nameof(SummaryText));
        }
    }

    public bool TelegramOk
    {
        get => _telegramOk;
        set => SetField(ref _telegramOk, value);
    }

    public string GoogleStatus
    {
        get => _googleStatus;
        set
        {
            if (SetField(ref _googleStatus, value))
                OnPropertyChanged(nameof(SummaryText));
        }
    }

    public bool GoogleOk
    {
        get => _googleOk;
        set => SetField(ref _googleOk, value);
    }

    public string CloudflareStatus
    {
        get => _cloudflareStatus;
        set
        {
            if (SetField(ref _cloudflareStatus, value))
                OnPropertyChanged(nameof(SummaryText));
        }
    }

    public bool CloudflareOk
    {
        get => _cloudflareOk;
        set => SetField(ref _cloudflareOk, value);
    }

    public string SummaryText
    {
        get
        {
            string dStatus = DiscordVoiceOk ? DiscordVoiceStatus : (DiscordAppOk ? DiscordAppStatus : "✗ Блок");
            string ytStatus = YouTubeStreamOk ? YouTubeStreamStatus : (YouTubeWebOk ? YouTubeWebStatus : "✗ Блок");
            string gStatus = GoogleOk ? GoogleStatus : "✗ Блок";
            string cfStatus = CloudflareOk ? CloudflareStatus : "✗ Блок";

            return $"Discord: {dStatus}  |  YouTube: {ytStatus}  |  Google: {gStatus}  |  CF: {cfStatus}";
        }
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

public class NetworkInfo : INotifyPropertyChanged
{
    private string _ip = "Определяется...";
    private string _isp = "Поиск провайдера...";
    private string _location = "Россия";
    private string _dpiStatus = "Проверка ТСПУ...";
    private string _badgeColor = "#9B9893";

    public string Ip
    {
        get => _ip;
        set => SetField(ref _ip, value);
    }

    public string Isp
    {
        get => _isp;
        set => SetField(ref _isp, value);
    }

    public string Location
    {
        get => _location;
        set => SetField(ref _location, value);
    }

    public string DpiStatus
    {
        get => _dpiStatus;
        set => SetField(ref _dpiStatus, value);
    }

    public string BadgeColor
    {
        get => _badgeColor;
        set => SetField(ref _badgeColor, value);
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
