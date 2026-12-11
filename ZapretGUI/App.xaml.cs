using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using WpfApp = System.Windows.Application;

namespace ZapretGUI;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : WpfApp
{
    private const string MutexName = @"Global\ZapretDesktop_SingleInstance_Mutex";
    private const string WakeupEventName = @"Global\ZapretDesktop_Wakeup_Event";
    private const string WindowMessageName = "ZapretDesktop_ShowFirstInstance";

    private static Mutex? _singleInstanceMutex;
    private static EventWaitHandle? _wakeupEvent;
    private static volatile bool _isAppRunning = true;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

    internal static void TrimMemory(bool compactGc)
    {
        try
        {
            if (compactGc)
            {
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            }
            SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
        }
        catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Cold start benchmark hook
        if (e.Args.Contains("--benchmark-startup", StringComparer.OrdinalIgnoreCase))
        {
            var elapsed = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;
            try
            {
                string appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZapretDesktop");
                Directory.CreateDirectory(appDataDir);
                string benchFile = Path.Combine(appDataDir, "startup_bench.txt");
                File.WriteAllText(benchFile, $"{elapsed:F1}");
            }
            catch { }
            Shutdown(0);
            return;
        }

        // Global single-instance Mutex check
        bool createdNew = false;
        try
        {
            _singleInstanceMutex = new Mutex(true, MutexName, out createdNew);
        }
        catch (AbandonedMutexException)
        {
            createdNew = true;
        }
        catch (Exception)
        {
            try
            {
                _singleInstanceMutex = new Mutex(true, @"Local\ZapretDesktop_SingleInstance_Mutex", out createdNew);
            }
            catch
            {
                createdNew = true;
            }
        }

        int currentPid = Environment.ProcessId;
        var otherProcesses = Process.GetProcessesByName("ZapretDesktop")
            .Where(p => p.Id != currentPid)
            .ToList();

        if (!createdNew || otherProcesses.Any())
        {
            // Another instance is already running: activate existing window and exit this instance
            SignalExistingInstance();
            foreach (var p in otherProcesses)
            {
                try
                {
                    AllowSetForegroundWindow(p.Id);
                    if (p.MainWindowHandle != IntPtr.Zero)
                    {
                        ShowWindow(p.MainWindowHandle, 9 /* SW_RESTORE */);
                        SetForegroundWindow(p.MainWindowHandle);
                    }
                }
                catch { }
                finally
                {
                    p.Dispose();
                }
            }
            Shutdown(0);
            return;
        }

        // Start wakeup listener to receive activation signals from future second instances
        StartWakeupListener();

        // Ensure embedded runtime payload is extracted for standalone deployments
        try
        {
            Services.PayloadExtractor.EnsureExtracted();
        }
        catch { }

        _ = System.Threading.Tasks.Task.Delay(2500).ContinueWith(_ => TrimMemory(compactGc: true));

        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            LogFatalException(args.ExceptionObject as Exception, "AppDomain Unhandled Exception");
        };

        DispatcherUnhandledException += (s, args) =>
        {
            LogFatalException(args.Exception, "Dispatcher Unhandled Exception");
            if (MainWindow == null || !MainWindow.IsLoaded)
            {
                args.Handled = false;
                try
                {
                    System.Windows.MessageBox.Show(
                        $"Ошибка запуска ZapretDesktop:\n\n{args.Exception.Message}\n\nПодробности записаны в crash.log",
                        "ZapretDesktop — Ошибка запуска",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
                catch { }
                Shutdown(1);
            }
            else
            {
                args.Handled = true;
            }
        };

        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, args) =>
        {
            LogFatalException(args.Exception, "TaskScheduler Unobserved Exception");
            args.SetObserved();
        };
    }

    private static void SignalExistingInstance()
    {
        // 1. Signal named EventWaitHandle
        try
        {
            if (EventWaitHandle.TryOpenExisting(WakeupEventName, out var existingEvent))
            {
                existingEvent.Set();
                existingEvent.Dispose();
            }
        }
        catch { }

        // 2. Broadcast registered window message
        try
        {
            uint wmShow = RegisterWindowMessage(WindowMessageName);
            if (wmShow != 0)
            {
                PostMessage((IntPtr)0xFFFF /* HWND_BROADCAST */, wmShow, IntPtr.Zero, IntPtr.Zero);
            }
        }
        catch { }

        // 3. Grant permission to bring window to foreground
        try
        {
            int currentPid = Environment.ProcessId;
            foreach (var p in Process.GetProcessesByName("ZapretDesktop"))
            {
                try
                {
                    if (p.Id != currentPid)
                    {
                        AllowSetForegroundWindow(p.Id);
                    }
                }
                catch { }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch { }
    }

    private void StartWakeupListener()
    {
        try
        {
            _wakeupEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeupEventName);
            var listenerThread = new Thread(() =>
            {
                while (_isAppRunning)
                {
                    try
                    {
                        if (_wakeupEvent.WaitOne())
                        {
                            if (!_isAppRunning) break;
                            Dispatcher.InvokeAsync(() =>
                            {
                                if (MainWindow is MainWindow mw)
                                {
                                    mw.ShowAndRestore();
                                }
                            });
                        }
                    }
                    catch
                    {
                        break;
                    }
                }
            })
            {
                IsBackground = true,
                Name = "SingleInstanceWakeupListener"
            };
            listenerThread.Start();
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isAppRunning = false;
        try { _wakeupEvent?.Set(); } catch { }
        try { _wakeupEvent?.Dispose(); } catch { }
        try
        {
            if (_singleInstanceMutex != null)
            {
                _singleInstanceMutex.ReleaseMutex();
                _singleInstanceMutex.Dispose();
            }
        }
        catch { }

        base.OnExit(e);
    }

    private static void LogFatalException(Exception? ex, string context)
    {
        if (ex == null) return;

        string errorMsg = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{context}]\n" +
                          $"Type: {ex.GetType().FullName}\n" +
                          $"Message: {ex.Message}\n" +
                          $"Stack: {ex.StackTrace}\n";

        if (ex.InnerException != null)
        {
            errorMsg += $"\nInner Exception: {ex.InnerException.GetType().FullName}\n" +
                        $"Inner Message: {ex.InnerException.Message}\n" +
                        $"Inner Stack: {ex.InnerException.StackTrace}\n";
        }

        try
        {
            string appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZapretDesktop");
            Directory.CreateDirectory(appDataDir);
            string logPath = Path.Combine(appDataDir, "crash.log");
            File.AppendAllText(logPath, errorMsg + "\n----------------------------------------\n");
        }
        catch { }

        try
        {
            System.Windows.MessageBox.Show(
                $"Произошла непредвиденная ошибка:\n\n{ex.Message}\n\nПодробности записаны в crash.log.",
                "Ошибка запуска ZapretDesktop",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch { }
    }
}
