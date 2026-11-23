using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Forms = System.Windows.Forms;
using Point = System.Windows.Point;

namespace ZapretGUI;

/// <summary>
/// Меню значка в трее в стиле приложения (вместо системного ContextMenuStrip).
/// Окно одно на всё время жизни: показывается у курсора и прячется при потере фокуса.
/// </summary>
public partial class TrayMenu : Window
{
    private const double ShadowMargin = 16; // совпадает с Margin корневого Border

    public event Action? ToggleZapretRequested;
    public event Action? ToggleTelegramRequested;
    public event Action? OpenRequested;
    public event Action? ExitRequested;

    private bool _closingForGood;

    public TrayMenu()
    {
        InitializeComponent();
        Deactivated += (_, _) => HideMenu();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) HideMenu(); };
    }

    /// <summary>Показать меню у текущей позиции курсора (физические пиксели экрана).</summary>
    public void ShowAtCursor()
    {
        var cursor = Forms.Cursor.Position;
        var work = Forms.Screen.FromPoint(cursor).WorkingArea;

        Opacity = 0;
        // Сначала показываем за пределами экрана, чтобы узнать DPI и размер окна
        Left = -10000; Top = -10000;
        Show();
        UpdateLayout();

        var src = PresentationSource.FromVisual(this);
        var m = src?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        Point c = m.Transform(new Point(cursor.X, cursor.Y));
        Point wa0 = m.Transform(new Point(work.Left, work.Top));
        Point wa1 = m.Transform(new Point(work.Right, work.Bottom));

        double w = ActualWidth, h = ActualHeight, s = ShadowMargin;
        // Правый нижний угол карточки — у курсора (панель задач снизу), с зажимом в рабочую область
        double left = c.X - w + s;
        double top = c.Y - h + s;
        left = Math.Max(wa0.X - s + 4, Math.Min(left, wa1.X - w + s - 4));
        top = Math.Max(wa0.Y - s + 4, Math.Min(top, wa1.Y - h + s - 4));
        bool fromTop = c.Y < (wa0.Y + wa1.Y) / 2; // панель задач сверху — выезжаем вниз
        Left = left; Top = top;

        Activate();
        Focus();

        var dur = new Duration(TimeSpan.FromMilliseconds(140));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
        Slide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(fromTop ? -6 : 6, 0, dur) { EasingFunction = ease });
    }

    public void HideMenu()
    {
        if (!IsVisible) return;
        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        Hide();
    }

    /// <summary>Закрыть окно окончательно (при выходе из приложения).</summary>
    public void CloseForGood()
    {
        _closingForGood = true;
        try { Close(); } catch { }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_closingForGood) { e.Cancel = true; HideMenu(); }
        base.OnClosing(e);
    }

    private void OnToggleZapret(object sender, RoutedEventArgs e) { ToggleZapretRequested?.Invoke(); }
    private void OnToggleTelegram(object sender, RoutedEventArgs e) { ToggleTelegramRequested?.Invoke(); }
    private void OnOpen(object sender, RoutedEventArgs e) { HideMenu(); OpenRequested?.Invoke(); }
    private void OnExit(object sender, RoutedEventArgs e) { HideMenu(); ExitRequested?.Invoke(); }
}
