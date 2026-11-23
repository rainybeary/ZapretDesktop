using System;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ZapretGUI.Services;

public sealed class VpnWatcherService : IDisposable
{
    private static readonly string[] VpnAdapterKeywords =
    {
        "happ", "wintun", "sing-box", "sing-tun", "singbox", "xray", "v2ray",
        "tun", "tap-windows", "wireguard", "hiddify", "nekoray", "nekobox",
        "clash", "mihomo", "amnezia", "outline", "proton", "mullvad", "warp"
    };

    private static readonly string[] VpnCoreProcesses =
    {
        "sing-box", "xray", "v2ray", "mihomo", "clash", "hysteria"
    };

    private CancellationTokenSource? _cts;
    private bool _isVpnActive;
    private string _activeVpnName = string.Empty;
    private bool _disposed;

    public bool IsVpnActive => _isVpnActive;
    public string ActiveVpnName => _activeVpnName;

    /// <summary>
    /// Событие вызывается при изменении состояния VPN: (bool isActive, string vpnName)
    /// </summary>
    public event Action<bool, string>? VpnStateChanged;

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();

        NetworkChange.NetworkAddressChanged += OnNetworkChange;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChange;

        var token = _cts.Token;
        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    CheckVpnState();
                    await Task.Delay(2000, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch { }
            }
        }, token);
    }

    public void Stop()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChange;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChange;
        try
        {
            _cts?.Cancel();
            _cts?.Dispose();
        }
        catch { }
        finally
        {
            _cts = null;
        }
    }

    private void OnNetworkChange(object? sender, EventArgs e) => CheckVpnState();
    private void OnNetworkAvailabilityChange(object? sender, NetworkAvailabilityEventArgs e) => CheckVpnState();

    public void CheckVpnState()
    {
        var (active, name) = DetectActiveVpn();
        if (active != _isVpnActive || (!string.IsNullOrEmpty(name) && name != _activeVpnName))
        {
            _isVpnActive = active;
            _activeVpnName = active ? name : string.Empty;
            VpnStateChanged?.Invoke(_isVpnActive, _activeVpnName);
        }
    }

    public static (bool IsActive, string Name) DetectActiveVpn()
    {
        // 1. Проверяем активные виртуальные сетевые адаптеры (TUN / WireGuard / Happ)
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces();
            foreach (var ni in interfaces)
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;

                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                string combined = $"{ni.Name} {ni.Description}".ToLowerInvariant();

                // Игнорируем стандартные системные адаптеры Windows
                if (combined.Contains("teredo") || combined.Contains("isatap") ||
                    combined.Contains("hyper-v") || combined.Contains("vmware") ||
                    combined.Contains("virtualbox") || combined.Contains("bluetooth"))
                {
                    continue;
                }

                foreach (var kw in VpnAdapterKeywords)
                {
                    if (combined.Contains(kw))
                    {
                        // Убеждаемся, что у интерфейса есть IPv4-адрес (туннель реально поднят)
                        var ipProps = ni.GetIPProperties();
                        if (ipProps.UnicastAddresses.Any(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork))
                        {
                            string displayName = combined.Contains("happ") ? "Happ VPN (TUN)" : $"VPN ({ni.Name})";
                            return (true, displayName);
                        }
                    }
                }
            }
        }
        catch { }

        // 2. Проверяем системный прокси Windows (когда Happ или другой клиент работает в режиме System Proxy)
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false);
            if (key != null)
            {
                int proxyEnable = Convert.ToInt32(key.GetValue("ProxyEnable", 0));
                string proxyServer = Convert.ToString(key.GetValue("ProxyServer", "")) ?? "";
                if (proxyEnable == 1 && !string.IsNullOrWhiteSpace(proxyServer))
                {
                    bool happRunning = IsProcessRunning("Happ") || IsProcessRunning("happ");
                    return (true, happRunning ? $"Happ (Системный прокси {proxyServer})" : $"Системный прокси ({proxyServer})");
                }
            }
        }
        catch { }

        // 3. Проверяем запущенные фоновые ядра (sing-box / xray), которые запускаются только при активном соединении
        foreach (var coreName in VpnCoreProcesses)
        {
            if (IsProcessRunning(coreName))
            {
                bool happRunning = IsProcessRunning("Happ") || IsProcessRunning("happ");
                return (true, happRunning ? $"Happ ({coreName})" : $"VPN ({coreName})");
            }
        }

        return (false, string.Empty);
    }

    private static bool IsProcessRunning(string name)
    {
        try
        {
            var procs = Process.GetProcessesByName(name);
            bool running = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return running;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            Stop();
        }
    }
}
