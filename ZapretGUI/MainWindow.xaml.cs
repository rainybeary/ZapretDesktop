using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using ZapretGUI.ViewModels;
using Forms = System.Windows.Forms;
using WpfApp = System.Windows.Application;

namespace ZapretGUI;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private Forms.NotifyIcon? _notifyIcon;
    private TrayMenu? _trayMenu;
    private bool _isExplicitExit = false;

    public MainWindow()
    {
        InitializeComponent();
        try
        {
            var iconUri = new Uri("pack://application:,,,/Assets/app_icon.ico");
            this.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(iconUri);
        }
        catch { }
        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;

        _viewModel.TitleBarColorChanged += UpdateTitleBarColor;

        StateChanged += (_, _) =>
        {
            UpdateLayoutForWindowState();
            if (WindowState == WindowState.Minimized || !IsVisible || !ShowInTaskbar)
            {
                _viewModel.PauseTimers();
            }
            else
            {
                _viewModel.ResumeTimers();
            }
        };

        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible || WindowState == WindowState.Minimized || !ShowInTaskbar)
            {
                _viewModel.PauseTimers();
            }
            else
            {
                _viewModel.ResumeTimers();
            }
        };

        InitTrayIcon();
        UpdateTrayTooltip();

        _viewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.ProtectionState) or nameof(MainViewModel.SelectedConfig) or nameof(MainViewModel.IsRunning))
            {
                Dispatcher.InvokeAsync(UpdateTrayTooltip);
            }
        };

        string[] args = Environment.GetCommandLineArgs();
        if (args.Contains("--tray", StringComparer.OrdinalIgnoreCase) || args.Contains("-tray", StringComparer.OrdinalIgnoreCase))
        {
            WindowState = WindowState.Minimized;
            ShowInTaskbar = false;
            Visibility = Visibility.Hidden;
            _viewModel.PauseTimers();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    public static extern uint RegisterWindowMessage(string lpString);

    public static readonly uint WM_SHOW_FIRST_INSTANCE = RegisterWindowMessage("ZapretDesktop_ShowFirstInstance");

    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 0x0002;
    private const int WM_GETMINMAXINFO = 0x0024;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private class MONITORINFO
    {
        public int cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MONITORINFO));
        public RECT rcMonitor = new RECT();
        public RECT rcWork = new RECT();
        public int dwFlags = 0;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr handle, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, MONITORINFO lpmi);

    private static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    // Цвет аргумента не используется: палитру окна задаёт ThemeManager (Light/Dark).
    public void UpdateTitleBarColor(System.Windows.Media.Color color)
    {
        try
        {
            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int dark = ZapretGUI.Theme.ThemeManager.IsDark ? 1 : 0;
            // DWMWA_USE_IMMERSIVE_DARK_MODE (20; 19 на ранних сборках Win10)
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));

            if (IsWindows11)
            {
                // Нативные скруглённые углы и тень DWM — без AllowsTransparency и артефактов по углам.
                int cornerPref = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref cornerPref, sizeof(int));

                // DWMWA_BORDER_COLOR: тонкая рамка в цвет темы (COLORREF = 0x00BBGGRR)
                var b = ZapretGUI.Theme.ThemeManager.BorderColor;
                int colorRef = b.R | (b.G << 8) | (b.B << 16);
                DwmSetWindowAttribute(hwnd, 34, ref colorRef, sizeof(int));
            }
        }
        catch { }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        UpdateTitleBarColor(_viewModel.AppThemeColor);

        var source = System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        source?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_SHOW_FIRST_INSTANCE && WM_SHOW_FIRST_INSTANCE != 0)
        {
            ShowAndRestore();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WM_GETMINMAXINFO)
        {
            WmGetMinMaxInfo(hwnd, lParam);
            handled = true;
            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    private void WmGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        try
        {
            var mmi = (MINMAXINFO)System.Runtime.InteropServices.Marshal.PtrToStructure(lParam, typeof(MINMAXINFO))!;
            IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                var monitorInfo = new MONITORINFO();
                GetMonitorInfo(monitor, monitorInfo);
                var rcWork = monitorInfo.rcWork;
                var rcMonitor = monitorInfo.rcMonitor;

                mmi.ptMaxPosition.X = Math.Abs(rcWork.Left - rcMonitor.Left);
                mmi.ptMaxPosition.Y = Math.Abs(rcWork.Top - rcMonitor.Top);
                mmi.ptMaxSize.X = Math.Abs(rcWork.Right - rcWork.Left);
                mmi.ptMaxSize.Y = Math.Abs(rcWork.Bottom - rcWork.Top);
            }
            System.Runtime.InteropServices.Marshal.StructureToPtr(mmi, lParam, true);
        }
        catch { }
    }

    private void UpdateLayoutForWindowState()
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowRootBorder.CornerRadius = new CornerRadius(0);
            WindowRootBorder.BorderThickness = new Thickness(0);
            WindowRootBorder.Margin = new Thickness(0);
            if (MaximizeButtonIcon != null)
            {
                MaximizeButtonIcon.Data = System.Windows.Media.Geometry.Parse("M 0 2.5 H 7.5 V 10 H 0 Z M 2.5 2.5 V 0 H 10 V 7.5 H 7.5");
            }
            if (MaximizeButton != null)
            {
                MaximizeButton.ToolTip = "Восстановить";
            }
        }
        else
        {
            WindowRootBorder.CornerRadius = new CornerRadius(0);
            // На Win11 рамку рисует DWM; на Win10 — тонкая граница самого окна.
            WindowRootBorder.BorderThickness = new Thickness(IsWindows11 ? 0 : 1);
            WindowRootBorder.Margin = new Thickness(0);
            if (MaximizeButtonIcon != null)
            {
                MaximizeButtonIcon.Data = System.Windows.Media.Geometry.Parse("M 0 0 H 10 V 10 H 0 Z");
            }
            if (MaximizeButton != null)
            {
                MaximizeButton.ToolTip = "Развернуть";
            }
        }
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateLayoutForWindowState();
        if (!ShowInTaskbar)
        {
            Hide();
        }
    }

    private void InitTrayIcon()
    {
        try
        {
            Icon? iconToUse = null;
            try
            {
                var icoResource = WpfApp.GetResourceStream(new Uri("pack://application:,,,/Assets/app_icon.ico"));
                if (icoResource?.Stream != null)
                {
                    using var baseIcon = new Icon(icoResource.Stream);
                    iconToUse = new Icon(baseIcon, Forms.SystemInformation.SmallIconSize);
                }
            }
            catch { }

            if (iconToUse == null)
            {
                string icoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "app_icon.ico");
                if (!File.Exists(icoPath))
                {
                    icoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app_icon.ico");
                }

                if (File.Exists(icoPath))
                {
                    try
                    {
                        using var baseIcon = new Icon(icoPath);
                        iconToUse = new Icon(baseIcon, Forms.SystemInformation.SmallIconSize);
                    }
                    catch { }
                }
            }

            if (iconToUse == null)
            {
                try
                {
                    var streamResource = WpfApp.GetResourceStream(new Uri("pack://application:,,,/Assets/app_icon.png"));
                    if (streamResource?.Stream != null)
                    {
                        using var bmp = new System.Drawing.Bitmap(streamResource.Stream);
                        IntPtr hIcon = bmp.GetHicon();
                        try
                        {
                            using var tempIcon = System.Drawing.Icon.FromHandle(hIcon);
                            iconToUse = (System.Drawing.Icon)tempIcon.Clone();
                        }
                        finally
                        {
                            DestroyIcon(hIcon);
                        }
                    }
                }
                catch { }
            }

            if (iconToUse == null)
            {
                iconToUse = SystemIcons.Application;
            }

            _trayMenu = new TrayMenu
            {
                DataContext = _viewModel
            };
            _trayMenu.ToggleZapretRequested += () =>
            {
                _viewModel.TogglePowerCommand.Execute(null);
                UpdateTrayTooltip();
            };
            _trayMenu.ToggleTelegramRequested += () =>
            {
                _viewModel.Telegram.TogglePowerCommand.Execute(null);
            };
            _trayMenu.OpenRequested += () => ShowAndRestore();
            _trayMenu.ExitRequested += () =>
            {
                _isExplicitExit = true;
                Close();
            };

            _notifyIcon = new Forms.NotifyIcon
            {
                Text = "ZapretDesktop",
                Visible = true,
                Icon = iconToUse
            };

            _notifyIcon.MouseUp += (s, e) =>
            {
                if (e.Button == Forms.MouseButtons.Right)
                {
                    _trayMenu?.ShowAtCursor();
                }
            };

            _notifyIcon.DoubleClick += (s, e) => ShowAndRestore();
        }
        catch { }
    }

    private void UpdateTrayTooltip()
    {
        if (_notifyIcon == null) return;
        string status = _viewModel.IsRunning ? "Активен" : "Отключен";
        string cfg = _viewModel.SelectedConfig?.Id ?? "Базовый";
        string text = $"ZapretDesktop: {status} ({cfg})";
        if (text.Length >= 64) text = text.Substring(0, 63);
        _notifyIcon.Text = text;
    }

    public void ShowAndRestore()
    {
        _viewModel.ResumeTimers();
        ShowInTaskbar = true;
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();

        try
        {
            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                ShowWindow(hwnd, 9 /* SW_RESTORE */);
                SetForegroundWindow(hwnd);
            }
        }
        catch { }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else if (e.LeftButton == MouseButtonState.Pressed)
        {
            ReleaseCapture();
            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.MinimizeToTray)
        {
            _viewModel.PauseTimers();
            Hide();
            App.TrimMemory(compactGc: true);
            _notifyIcon?.ShowBalloonTip(1500, "ZapretDesktop", "Приложение свернуто в системный трей.", Forms.ToolTipIcon.Info);
        }
        else
        {
            Close();
        }
    }

    private bool _isCleanupCompleted = false;
    private bool _isClosingStarted = false;

    private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isCleanupCompleted)
            return;

        if (!_isExplicitExit && _viewModel.MinimizeToTray)
        {
            e.Cancel = true;
            _viewModel.PauseTimers();
            Hide();
            App.TrimMemory(compactGc: true);
            return;
        }

        if (_isClosingStarted)
        {
            e.Cancel = true;
            return;
        }

        _isClosingStarted = true;
        e.Cancel = true;
        _isExplicitExit = true;
        Hide();

        try
        {
            await _viewModel.ShutdownAsync();
        }
        catch { }

        try { _viewModel.Cleanup(); } catch { }

        if (_trayMenu != null)
        {
            _trayMenu.CloseForGood();
            _trayMenu = null;
        }

        if (_notifyIcon != null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        _isCleanupCompleted = true;
        WpfApp.Current.Shutdown();
    }
}