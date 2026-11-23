using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using ZapretGUI.Theme;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;
using Rectangle = System.Windows.Shapes.Rectangle;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using FontFamily = System.Windows.Media.FontFamily;
using Pen = System.Windows.Media.Pen;

namespace ZapretGUI.Controls;

/// <summary>
/// Фоновая сцена окна: мягкие размытые лучи света и парящие 3D-кубы.
/// • полосы подсвечиваются там, где курсор, кубы и камера слегка следуют за ним (параллакс);
/// • при включении обхода кубы собираются в композицию, по полосам расходится световая волна;
/// • при выключении кубы расходятся и гаснут, во время подключения бежит «сканирующая» волна;
/// • на остальных страницах сцена уходит вглубь (размытие + затемнение), чтобы не мешать контенту.
/// Всё рисуется в одном цикле CompositionTarget.Rendering; цикл простаивает, если окно свернуто.
/// </summary>
public sealed class AmbientScene : Grid
{
    // ------------------------------------------------------------------ DP
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(string), typeof(AmbientScene), new PropertyMetadata("Off", OnModeChanged));
    public static readonly DependencyProperty IsHeroProperty = DependencyProperty.Register(
        nameof(IsHero), typeof(bool), typeof(AmbientScene), new PropertyMetadata(true, OnVisualChanged));
    public static readonly DependencyProperty ShowCubesProperty = DependencyProperty.Register(
        nameof(ShowCubes), typeof(bool), typeof(AmbientScene), new PropertyMetadata(true, OnVisualChanged));
    public static readonly DependencyProperty ShowRibsProperty = DependencyProperty.Register(
        nameof(ShowRibs), typeof(bool), typeof(AmbientScene), new PropertyMetadata(true, OnVisualChanged));
    public static readonly DependencyProperty AnimateProperty = DependencyProperty.Register(
        nameof(Animate), typeof(bool), typeof(AmbientScene), new PropertyMetadata(true, OnVisualChanged));

    public static readonly DependencyProperty ShowEspProperty = DependencyProperty.Register(
        nameof(ShowEsp), typeof(bool), typeof(AmbientScene), new PropertyMetadata(true, OnVisualChanged));
    /// <summary>ESP-рамки с подписями вокруг кубов.</summary>
    public bool ShowEsp { get => (bool)GetValue(ShowEspProperty); set => SetValue(ShowEspProperty, value); }

    /// <summary>On / Busy / Paused / Error / Off.</summary>
    public string Mode { get => (string)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    /// <summary>Сцена «на переднем плане» (главная страница).</summary>
    public bool IsHero { get => (bool)GetValue(IsHeroProperty); set => SetValue(IsHeroProperty, value); }
    public bool ShowCubes { get => (bool)GetValue(ShowCubesProperty); set => SetValue(ShowCubesProperty, value); }
    public bool ShowRibs { get => (bool)GetValue(ShowRibsProperty); set => SetValue(ShowRibsProperty, value); }
    public bool Animate { get => (bool)GetValue(AnimateProperty); set => SetValue(AnimateProperty, value); }

    // ------------------------------------------------------------------ layers
    private readonly Backdrop _backdrop;
    private readonly Viewport3D _viewport = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly BlurEffect _blur = new() { Radius = 0, RenderingBias = RenderingBias.Performance };
    private readonly Rectangle _bgRect = new() { IsHitTestVisible = false };
    private readonly BlurEffect _lightBlur = new() { Radius = 22, RenderingBias = RenderingBias.Performance, KernelType = KernelType.Gaussian };
    private readonly Rectangle _grain = new() { IsHitTestVisible = false };

    // 3D
    private readonly PerspectiveCamera _camera = new() { FieldOfView = 42, NearPlaneDistance = 0.1, FarPlaneDistance = 100 };
    private readonly AmbientLight _ambient = new();
    private readonly DirectionalLight _key = new() { Direction = new Vector3D(-0.35, -0.8, -0.5) };
    private readonly DirectionalLight _rim = new() { Direction = new Vector3D(-0.5, 0.7, -0.5) };
    private readonly ScaleTransform3D _clusterScale = new(1, 1, 1);
    private readonly AxisAngleRotation3D _clusterYaw = new(new Vector3D(0, 1, 0), 0);
    private readonly AxisAngleRotation3D _clusterPitch = new(new Vector3D(1, 0, 0), 0);
    private readonly TranslateTransform3D _clusterMove = new();
    private readonly Cube[] _cubes;

    // state
    private ScenePalette _pal;
    private bool _running, _dirty = true;
    private bool _isSettled;
    private Window? _ownerWindow;
    private long _lastFrameTicks;
    private TimeSpan _lastTime;
    private double _t, _mx, _my, _mouseX = -9999, _presence;
    private double _level, _focus = 1, _busy;
    private double _burstAge = 99;
    private double _modeTime;
    private readonly Random _rnd = new(1337);
    private double _nextNudge = 1.5, _nextRelabel = 2.0, _lockUntil = 3.0, _lockAge = 99;
    private int _lock = 3;
    private readonly EspLayer _esp;
    private readonly Transform3DGroup _clusterTransform = new();
    private ModelVisual3D _sceneVisual = null!;
    private Point _clusterScreen;

    private const double CamDist = 9.0;

    public AmbientScene()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        _pal = ThemeManager.Scene;

        // Фон — отдельный прямоугольник (без размытия), свет поверх него — размыт.
        Children.Add(_bgRect);
        _backdrop = new Backdrop(this) { Effect = _lightBlur };
        Children.Add(_backdrop);

        _viewport.Effect = _blur;
        _viewport.Camera = _camera;
        var root = new Model3DGroup();
        root.Children.Add(_ambient);
        root.Children.Add(_key);
        root.Children.Add(_rim);

        var cluster = new Model3DGroup();
        var ct = _clusterTransform;
        ct.Children.Add(_clusterScale);
        ct.Children.Add(new RotateTransform3D(_clusterYaw));
        ct.Children.Add(new RotateTransform3D(_clusterPitch));
        ct.Children.Add(_clusterMove);
        cluster.Transform = ct;

        _cubes = BuildCubes();
        foreach (var c in _cubes) cluster.Children.Add(c.Model);
        root.Children.Add(cluster);
        _sceneVisual = new ModelVisual3D { Content = root };
        _viewport.Children.Add(_sceneVisual);
        Children.Add(_viewport);
        _esp = new EspLayer(this);
        Children.Add(_esp);

        Children.Add(_grain);
        _grain.Fill = BuildGrainBrush();
        RenderOptions.SetBitmapScalingMode(_grain, BitmapScalingMode.NearestNeighbor);

        ApplyPalette();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) =>
        {
            _dirty = true;
            _isSettled = false;
            UpdateLoopState();
        };
        SizeChanged += (_, _) =>
        {
            _dirty = true;
            _isSettled = false;
            UpdateLoopState();
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _ownerWindow = Window.GetWindow(this);
        if (_ownerWindow != null)
        {
            _ownerWindow.StateChanged += OnWindowStateChanged;
            _ownerWindow.IsVisibleChanged += OnWindowVisibilityChanged;
        }
        _dirty = true;
        _isSettled = false;
        SnapToTargets();
        UpdateLoopState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_ownerWindow != null)
        {
            _ownerWindow.StateChanged -= OnWindowStateChanged;
            _ownerWindow.IsVisibleChanged -= OnWindowVisibilityChanged;
            _ownerWindow = null;
        }
        StopLoop();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (_ownerWindow?.WindowState == WindowState.Minimized)
        {
            StopLoop();
        }
        else
        {
            _dirty = true;
            _isSettled = false;
            UpdateLoopState();
        }
    }

    private void OnWindowVisibilityChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (_ownerWindow?.IsVisible != true)
        {
            StopLoop();
        }
        else
        {
            _dirty = true;
            _isSettled = false;
            UpdateLoopState();
        }
    }

    // ------------------------------------------------------------------ lifecycle
    private bool ShouldRunLoop()
    {
        if (!IsVisible || ActualWidth < 4 || ActualHeight < 4) return false;
        if (_ownerWindow != null)
        {
            if (!_ownerWindow.IsVisible) return false;
            if (_ownerWindow.WindowState == WindowState.Minimized) return false;
        }
        if (Animate) return true;
        if (!_isSettled) return true;
        if (_dirty) return true;
        return false;
    }

    public void StartLoop()
    {
        if (_running) return;
        if (!ShouldRunLoop()) return;
        _running = true;
        _lastFrameTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        ThemeManager.Changed -= OnThemeChanged;
        ThemeManager.Changed += OnThemeChanged;
        CompositionTarget.Rendering -= OnRendering;
        CompositionTarget.Rendering += OnRendering;
    }

    public void StopLoop()
    {
        if (!_running) return;
        _running = false;
        ThemeManager.Changed -= OnThemeChanged;
        CompositionTarget.Rendering -= OnRendering;
    }

    public void UpdateLoopState()
    {
        if (ShouldRunLoop())
        {
            StartLoop();
        }
        else
        {
            StopLoop();
        }
    }

    private void OnThemeChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnThemeChanged)); return; }
        _pal = ThemeManager.Scene ?? _pal;
        ApplyPalette();
        _dirty = true;
        _isSettled = false;
        UpdateLoopState();
    }

    private static void OnModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var s = (AmbientScene)d;
        var was = e.OldValue as string;
        var now = e.NewValue as string;
        s._modeTime = s._t;
        if (now == "On" && was != "On" && s.Animate) s._burstAge = 0;   // «действие» при включении
        if (!s.Animate) s.SnapToTargets();
        s._dirty = true;
        s._isSettled = false;
        s.UpdateLoopState();
    }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var s = (AmbientScene)d;
        s._viewport.Visibility = s.ShowCubes ? Visibility.Visible : Visibility.Collapsed;
        s._esp.Visibility = s.ShowCubes && s.ShowEsp ? Visibility.Visible : Visibility.Collapsed;
        if (!s.Animate) s.SnapToTargets();
        s._dirty = true;
        s._isSettled = false;
        s.UpdateLoopState();
    }

    // ------------------------------------------------------------------ targets
    private double TargetLevel => Mode switch { "On" => 1.0, "Busy" => 0.8, "Paused" => 0.55, "Error" => 0.45, _ => 0.38 };
    private double TargetAssemble(int i) => Mode switch
    {
        "On" => 1.0,
        "Busy" => 0.72 + 0.12 * Math.Sin(_t * 2.6 + i),
        "Paused" => 0.5,
        "Error" => 0.25,
        _ => 0.0
    };

    private void SnapToTargets()
    {
        _level = TargetLevel;
        _focus = IsHero ? 1 : 0;
        _busy = Mode == "Busy" ? 1 : 0;
        _burstAge = 99;
        for (int i = 0; i < _cubes.Length; i++) { _cubes[i].A = TargetAssemble(i); _cubes[i].V = 0; }
        _dirty = true;
        _isSettled = false;
    }

    // ------------------------------------------------------------------ frame
    private void OnRendering(object? sender, EventArgs e)
    {
        if (!IsVisible || ActualWidth < 4 || ActualHeight < 4)
        {
            StopLoop();
            return;
        }

        var win = _ownerWindow ?? Window.GetWindow(this);
        if (win != null && (win.WindowState == WindowState.Minimized || !win.IsVisible))
        {
            StopLoop();
            return;
        }

        long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        double elapsedMs = (nowTicks - _lastFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        bool isWindowActive = win?.IsActive ?? true;
        double minFrameMs = !isWindowActive ? 40.0 : (!IsHero && _focus < 0.02 ? 66.0 : 15.0);
        if (elapsedMs < minFrameMs) return;
        _lastFrameTicks = nowTicks;

        var now = e is RenderingEventArgs re ? re.RenderingTime : TimeSpan.FromTicks(DateTime.Now.Ticks);
        double dt = _lastTime == TimeSpan.Zero ? 1 / 60.0 : (now - _lastTime).TotalSeconds;
        if (dt <= 0) return; // тот же кадр
        _lastTime = now;
        dt = Math.Min(dt, 0.05);

        bool animate = Animate;
        if (!animate && !_dirty && _isSettled)
        {
            StopLoop();
            return;
        }
        _dirty = false;

        if (animate)
        {
            _t += dt;
            // курсор: нормализованные координаты -1..1, мягкое сглаживание
            var p = Mouse.GetPosition(this);
            bool inside = win == null || win.IsActive || (p.X >= 0 && p.Y >= 0 && p.X <= ActualWidth && p.Y <= ActualHeight);
            double nx = Math.Clamp(p.X / ActualWidth * 2 - 1, -1.3, 1.3);
            double ny = Math.Clamp(p.Y / ActualHeight * 2 - 1, -1.3, 1.3);
            double k = 1 - Math.Exp(-dt * 4.0);
            _mx += (nx - _mx) * k;
            _my += (ny - _my) * k;
            _mouseX = _mouseX < -9000 ? p.X : _mouseX + (p.X - _mouseX) * (1 - Math.Exp(-dt * 9.0));
            _presence += ((inside ? 1 : 0) - _presence) * (1 - Math.Exp(-dt * 3.0));

            double s = 1 - Math.Exp(-dt * 2.2);
            _level += (TargetLevel - _level) * s;
            _focus += ((IsHero ? 1 : 0) - _focus) * (1 - Math.Exp(-dt * 4.5));
            _busy += ((Mode == "Busy" ? 1 : 0) - _busy) * s;
            _burstAge += dt;

            UpdateRandomEvents(dt);

            for (int i = 0; i < _cubes.Length; i++)
            {
                var c = _cubes[i];
                // случайный «толчок»: плавно уводит блок в новую точку
                var na = (c.NudgeTarget - c.Nudge) * 5.0 - c.NudgeVel * 3.2;
                c.NudgeVel += na * dt;
                c.Nudge += c.NudgeVel * dt;
                c.Health += (c.HealthTarget - c.Health) * (1 - Math.Exp(-dt * 2.0));
                // каскад: каждый следующий куб реагирует чуть позже
                double target = (_t - _modeTime) > i * 0.06 ? TargetAssemble(i) : c.A;
                double acc = (target - c.A) * 26.0 - c.V * 6.5; // пружина с лёгким перелётом
                c.V += acc * dt;
                c.A += c.V * dt;
            }
        }

        UpdateCubes();
        _backdrop.InvalidateVisual();
        if (_esp.Visibility == Visibility.Visible) { ProjectBoxes(); _esp.InvalidateVisual(); }
        if (!animate) _isSettled = true;
    }

    private static readonly string[] EspNames = { "box", "node", "pkt", "dpi", "sni", "tls", "quic", "hop", "rst", "seg" };

    private void UpdateRandomEvents(double dt)
    {
        _lockAge += dt;
        if (_t >= _nextNudge)
        {
            var c = _cubes[_rnd.Next(_cubes.Length)];
            c.NudgeTarget = new Vector3D((_rnd.NextDouble() - 0.5) * 0.7, (_rnd.NextDouble() - 0.5) * 0.5, (_rnd.NextDouble() - 0.5) * 0.6);
            _nextNudge = _t + 0.8 + _rnd.NextDouble() * 1.8;
        }
        if (_t >= _nextRelabel)
        {
            var c = _cubes[_rnd.Next(_cubes.Length)];
            c.Label = RandomLabel();
            c.HealthTarget = 0.25 + _rnd.NextDouble() * 0.75;
            c.LabelFlash = 1;
            _nextRelabel = _t + 0.6 + _rnd.NextDouble() * 1.4;
        }
        if (_t >= _lockUntil)
        {
            int next; do next = _rnd.Next(_cubes.Length); while (next == _lock && _cubes.Length > 1);
            _lock = next; _lockAge = 0;
            _lockUntil = _t + 2.5 + _rnd.NextDouble() * 3.0;
        }
        foreach (var c in _cubes) c.LabelFlash = Math.Max(0, c.LabelFlash - dt * 2.5);
    }

    private string RandomLabel() => $"{EspNames[_rnd.Next(EspNames.Length)]} {_rnd.Next(1, 10)}.{_rnd.Next(0, 10)}";

    /// <summary>Проецирует 8 вершин каждого куба на экран и считает 2D-рамку.</summary>
    private void ProjectBoxes()
    {
        GeneralTransform3DTo2D? tr = null;
        try { tr = _sceneVisual.TransformToAncestor(_viewport); } catch { }
        foreach (var c in _cubes)
        {
            c.BoxVisible = false;
            if (tr == null) continue;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            bool ok = true;
            Point3D center = new();
            for (int k = 0; k < 8 && ok; k++)
            {
                var p = new Point3D((k & 1) == 0 ? -0.5 : 0.5, (k & 2) == 0 ? -0.5 : 0.5, (k & 4) == 0 ? -0.5 : 0.5);
                p = c.Model.Transform.Transform(p);
                p = _clusterTransform.Transform(p);
                center += (Vector3D)p / 8;
                if (!tr.TryTransform(p, out var sp)) { ok = false; break; }
                minX = Math.Min(minX, sp.X); maxX = Math.Max(maxX, sp.X);
                minY = Math.Min(minY, sp.Y); maxY = Math.Max(maxY, sp.Y);
            }
            if (!ok || maxX - minX < 4) continue;
            c.Box = new Rect(minX - 5, minY - 5, maxX - minX + 10, maxY - minY + 10);
            c.Distance = (center - _camera.Position).Length * 2.4;
            c.BoxVisible = true;
        }
    }

    private void UpdateCubes()
    {
        double focus = _focus;
        // Камера: лёгкий параллакс от курсора
        double camX = _mx * 0.35, camY = -_my * 0.22;
        _camera.Position = new Point3D(camX, camY, CamDist);
        _camera.LookDirection = new Vector3D(-camX * 0.6, -camY * 0.6, -CamDist);

        // Положение композиции: на главной — справа сверху, на других страницах — дальше и правее
        var center = new Vector3D(Lerp(2.9, 2.15, focus), Lerp(0.35, 0.55, focus), Lerp(-2.2, 0, focus));
        double scale = Lerp(0.55, 0.6, focus);
        _clusterMove.OffsetX = center.X; _clusterMove.OffsetY = center.Y; _clusterMove.OffsetZ = center.Z;
        _clusterScale.ScaleX = _clusterScale.ScaleY = _clusterScale.ScaleZ = scale;
        _clusterYaw.Angle = -18 + _mx * 14 + 6 * Math.Sin(_t * 0.17);
        _clusterPitch.Angle = 12 + _my * 8;

        // Проекция центра на экран — для ореола и световой волны
        double halfW = (CamDist - center.Z) * Math.Tan(21 * Math.PI / 180);
        double halfH = halfW * ActualHeight / Math.Max(1, ActualWidth);
        _clusterScreen = new Point(
            ActualWidth / 2 + (center.X - camX) / halfW * ActualWidth / 2,
            ActualHeight / 2 - (center.Y - camY) / halfH * ActualHeight / 2);

        _viewport.Opacity = 0.32 + 0.68 * focus;
        double blurRadius = (1 - focus) * 20;
        if (blurRadius <= 0.1)
        {
            if (_viewport.Effect != null) _viewport.Effect = null;
        }
        else
        {
            if (_viewport.Effect == null) _viewport.Effect = _blur;
            _blur.Radius = blurRadius;
        }

        double level = _level;
        double burst = _burstAge < 1.6 ? Math.Sin(Math.PI * Math.Min(1, _burstAge / 0.9)) : 0;
        _key.Color = Scale(_pal.KeyLight, 0.55 + 0.45 * level);
        _rim.Color = Scale(_pal.RimLight, 0.35 + 0.65 * level + 0.4 * burst);
        _ambient.Color = _pal.Ambient;

        for (int i = 0; i < _cubes.Length; i++)
        {
            var c = _cubes[i];
            double a = c.A;
            double bob = 0.07 * Math.Sin(_t * 0.8 + c.Phase);
            var pos = c.Rest + (c.Assembled - c.Rest) * a;
            // хаотичное блуждание: сумма синусов со случайными частотами + случайные толчки
            double amp = 0.12 + 0.12 * (1 - Math.Clamp(a, 0, 1));
            var wv = c.Wv;
            pos += new Vector3D(
                amp * (Math.Sin(_t * wv[0] + wv[1]) + 0.5 * Math.Sin(_t * wv[2] + wv[3])),
                amp * 0.8 * (Math.Sin(_t * wv[4] + wv[5]) + 0.5 * Math.Sin(_t * wv[2] * 1.3 + wv[1])),
                amp * (Math.Sin(_t * wv[6] + wv[7]))) + c.Nudge;
            if (burst > 0)
            {
                var dir = c.Assembled; if (dir.Length > 0.01) dir.Normalize();
                pos += dir * 0.32 * burst;   // «вдох» при включении
            }
            c.Move.OffsetX = pos.X; c.Move.OffsetY = pos.Y + bob; c.Move.OffsetZ = pos.Z;

            double ra = 1 - Math.Clamp(a, 0, 1);
            double yaw = c.Yaw + 7 * Math.Sin(_t * 0.3 + c.Phase) + ra * c.RestYaw + _mx * 6 * c.Depth + _busy * 25 * Math.Sin(_t * 1.7 + c.Phase);
            double pitch = c.Pitch + 4 * Math.Sin(_t * 0.23 + c.Phase * 1.3) + ra * c.RestPitch + _my * 4 * c.Depth;
            var q = new Quaternion(new Vector3D(0, 1, 0), yaw) * new Quaternion(new Vector3D(1, 0, 0), pitch) * new Quaternion(new Vector3D(0, 0, 1), c.Roll * (0.3 + ra));
            c.Rotation.Quaternion = q;

            double sc = 1 + 0.08 * burst * (i % 2 == 0 ? 1 : 0.6);
            c.Scale.ScaleX = c.Size.X * sc; c.Scale.ScaleY = c.Size.Y * sc; c.Scale.ScaleZ = c.Size.Z * sc;

            double lit = Math.Clamp(a, 0, 1) * (0.6 + 0.4 * level);
            c.Diffuse.Color = ThemeManager.Mix(_pal.CubeOff, _pal.CubeOn, lit);
            c.Glow.Color = Scale(_pal.Emissive, 0.25 + 0.75 * lit + 0.6 * burst);
        }
    }

    // ------------------------------------------------------------------ palette
    private void ApplyPalette()
    {
        _backdrop.RebuildBrushes(_pal);
        _bgRect.Fill = _backdrop.Background;
        _grain.Opacity = _pal.GrainOpacity;
    }

    /// <summary>Плёночное зерно: случайный шум 128×128, тайлится.</summary>
    private static Brush BuildGrainBrush()
    {
        const int n = 128;
        var px = new byte[n * n * 4];
        var rnd = new Random(7);
        for (int i = 0; i < n * n; i++)
        {
            byte v = (byte)rnd.Next(256);
            px[i * 4] = v; px[i * 4 + 1] = v; px[i * 4 + 2] = v; px[i * 4 + 3] = 255;
        }
        var bmp = BitmapSource.Create(n, n, 96, 96, PixelFormats.Bgra32, null, px, n * 4);
        bmp.Freeze();
        var brush = new ImageBrush(bmp)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, n, n),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None
        };
        brush.Freeze();
        return brush;
    }

    // ------------------------------------------------------------------ cubes
    private sealed class Cube
    {
        public Vector3D Assembled, Rest, Size;
        public double Yaw, Pitch, Roll, RestYaw, RestPitch, Phase, Depth;
        public double A, V;
        public double[] Wv = new double[8];
        public Vector3D Nudge, NudgeTarget, NudgeVel;
        public string Label = "box 1.0";
        public double Health = 0.8, HealthTarget = 0.8, LabelFlash, Distance;
        public Rect Box;
        public bool BoxVisible;
        public GeometryModel3D Model = null!;
        public ScaleTransform3D Scale = new();
        public QuaternionRotation3D Rotation = new();
        public TranslateTransform3D Move = new();
        public SolidColorBrush Diffuse = new();
        public SolidColorBrush Glow = new();
    }

    private Cube[] BuildCubes()
    {
        // Композиция в духе «парящих блоков»: кубы и плоские плиты разного размера.
        // (x, y, z) собранного положения, размеры (w, h, d), базовые углы.
        var defs = new (double x, double y, double z, double w, double h, double d, double yaw, double pitch, double roll)[]
        {
            ( 0.00,  1.45,  0.0, 1.05, 0.80, 0.85,  -8,  8,  0),
            (-1.05,  0.40,  0.3, 0.85, 0.65, 0.75,  10,  6,  0),
            ( 1.05,  0.55, -0.3, 0.95, 0.42, 0.65, -14, 10,  0),
            ( 0.05, -0.10,  0.5, 0.90, 0.70, 0.75,   4,  4,  0),
            ( 0.70,  0.05, -0.7, 1.00, 0.16, 0.55, -10, 14,  0),
            (-0.70, -0.95,  0.2, 0.90, 0.48, 0.65,   6,  8,  0),
            ( 1.00, -1.00,  0.1, 0.95, 0.22, 0.55, -18, 12,  0),
            (-1.75, -1.40,  0.7, 0.80, 0.80, 0.22,  24, -6, -8),
            ( 0.10, -1.75, -0.5, 0.60, 0.60, 0.60,  16,  10, 0),
        };
        var mesh = BuildBoxMesh();
        var rnd = new Random(42);
        var result = new Cube[defs.Length];
        for (int i = 0; i < defs.Length; i++)
        {
            var d = defs[i];
            var c = new Cube
            {
                Assembled = new Vector3D(d.x, d.y, d.z),
                Size = new Vector3D(d.w, d.h, d.d),
                Yaw = d.yaw, Pitch = d.pitch, Roll = d.roll,
                Phase = rnd.NextDouble() * Math.PI * 2,
                Depth = 0.5 + rnd.NextDouble(),
                RestYaw = (rnd.NextDouble() * 2 - 1) * 55,
                RestPitch = (rnd.NextDouble() * 2 - 1) * 35,
            };
            // В выключенном состоянии блоки расходятся шире и опускаются вниз
            for (int w = 0; w < 8; w++) c.Wv[w] = (w % 2 == 0) ? 0.25 + rnd.NextDouble() * 0.55 : rnd.NextDouble() * Math.PI * 2;
            c.Label = $"{EspNames[i % EspNames.Length]} {rnd.Next(1, 10)}.{rnd.Next(0, 10)}";
            c.Health = c.HealthTarget = 0.35 + rnd.NextDouble() * 0.65;
            c.Rest = new Vector3D(d.x * 1.75 + (rnd.NextDouble() - 0.5) * 0.6, d.y * 1.2 - 1.1 - rnd.NextDouble() * 0.4, d.z * 1.5 - 0.8);

            var mat = new MaterialGroup();
            mat.Children.Add(new DiffuseMaterial(c.Diffuse));
            mat.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255)), 28));
            mat.Children.Add(new EmissiveMaterial(c.Glow));

            var t = new Transform3DGroup();
            t.Children.Add(c.Scale);
            t.Children.Add(new RotateTransform3D(c.Rotation));
            t.Children.Add(c.Move);
            c.Model = new GeometryModel3D(mesh, mat) { BackMaterial = null, Transform = t };
            result[i] = c;
        }
        return result;
    }

    private static MeshGeometry3D BuildBoxMesh()
    {
        var m = new MeshGeometry3D();
        void Face(Vector3D n, Vector3D u, Vector3D v)
        {
            int start = m.Positions.Count;
            var c = (Point3D)(n * 0.5);
            m.Positions.Add(c - u * 0.5 - v * 0.5);
            m.Positions.Add(c + u * 0.5 - v * 0.5);
            m.Positions.Add(c + u * 0.5 + v * 0.5);
            m.Positions.Add(c - u * 0.5 + v * 0.5);
            for (int i = 0; i < 4; i++) m.Normals.Add(n);
            m.TriangleIndices.Add(start); m.TriangleIndices.Add(start + 1); m.TriangleIndices.Add(start + 2);
            m.TriangleIndices.Add(start); m.TriangleIndices.Add(start + 2); m.TriangleIndices.Add(start + 3);
        }
        // u × v = n — обход против часовой стрелки, грани смотрят наружу
        Face(new Vector3D(0, 0, 1), new Vector3D(1, 0, 0), new Vector3D(0, 1, 0));
        Face(new Vector3D(0, 0, -1), new Vector3D(-1, 0, 0), new Vector3D(0, 1, 0));
        Face(new Vector3D(1, 0, 0), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0));
        Face(new Vector3D(-1, 0, 0), new Vector3D(0, 0, 1), new Vector3D(0, 1, 0));
        Face(new Vector3D(0, 1, 0), new Vector3D(1, 0, 0), new Vector3D(0, 0, -1));
        Face(new Vector3D(0, -1, 0), new Vector3D(1, 0, 0), new Vector3D(0, 0, 1));
        m.Freeze();
        return m;
    }

    // ------------------------------------------------------------------ backdrop (фон + ореол + полосы)
    private sealed class Backdrop : FrameworkElement
    {
        private readonly AmbientScene _s;
        public Brush Background { get; private set; } = Brushes.Black;
        private Brush _haze = Brushes.Transparent, _rib = Brushes.White, _ribErr = Brushes.Red;
        private double _ribGain = 1;

        public Backdrop(AmbientScene s) { _s = s; IsHitTestVisible = false; }

        public void RebuildBrushes(ScenePalette p)
        {
            var bg = new LinearGradientBrush(p.Top, p.Bottom, 90);
            bg.Freeze(); Background = bg;

            var haze = new RadialGradientBrush();
            haze.GradientStops.Add(new GradientStop(ThemeManager.WithAlpha(p.Haze, 0xB0), 0));
            haze.GradientStops.Add(new GradientStop(ThemeManager.WithAlpha(p.Haze, 0x40), 0.5));
            haze.GradientStops.Add(new GradientStop(ThemeManager.WithAlpha(p.Haze, 0x00), 1));
            haze.Freeze(); _haze = haze;

            _rib = RibBrush(p.Rib);
            _ribErr = RibBrush(p.RibError);
            _ribGain = ThemeManager.IsDark ? 0.9 : 0.55;
        }

        private static Brush RibBrush(Color c)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            g.GradientStops.Add(new GradientStop(ThemeManager.WithAlpha(c, 0x00), 0.0));
            g.GradientStops.Add(new GradientStop(ThemeManager.WithAlpha(c, 0x30), 0.3));
            g.GradientStops.Add(new GradientStop(ThemeManager.WithAlpha(c, 0xFF), 0.72));
            g.GradientStops.Add(new GradientStop(ThemeManager.WithAlpha(c, 0x70), 1.0));
            g.Freeze();
            return g;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 2 || h < 2) return;

            var s = _s;
            double level = s._level, focus = s._focus;
            var cs = s._clusterScreen;

            // Ореол за кубами
            if (s.ShowCubes)
            {
                dc.PushOpacity(Math.Clamp(0.25 + 0.6 * level, 0, 1) * (0.45 + 0.55 * focus));
                dc.DrawEllipse(_haze, null, cs, w * 0.42, h * 0.55);
                dc.Pop();
            }

            if (!s.ShowRibs) return;

            // Световые полосы
            const double spacing = 46;
            double shift = -s._mx * 14;                       // параллакс слоя
            double cursorX = s._mouseX;
            double sigmaC = 170, sigmaH = w * 0.34;
            double sweepX = ((s._t * 0.55) % 1.4) * w * 1.3 - w * 0.15;
            double burstR = s._burstAge * w * 0.75;
            double burstFade = Math.Max(0, 1 - s._burstAge / 1.5);
            var ribBrush = s.Mode == "Error" ? _ribErr : _rib;
            double dim = (0.3 + 0.7 * focus) * _ribGain;

            int first = (int)Math.Floor((0 - shift) / spacing) - 1;
            int last = (int)Math.Ceiling((w - shift) / spacing) + 1;
            for (int k = first; k <= last; k++)
            {
                double x = k * spacing + shift;
                double h1 = Hash(k), h2 = Hash(k + 911), h3 = Hash(k * 7 + 13);
                double baseB = 0.18 + 0.82 * h1 * h1;
                double flicker = 0.78 + 0.22 * Math.Sin(s._t * (0.5 + h2 * 0.7) + h2 * 6.28);
                double nearCluster = 0.12 + 0.88 * Math.Exp(-Sq(x - cs.X) / (2 * sigmaH * sigmaH));
                double b = baseB * flicker * nearCluster * level;
                b += 0.55 * s._presence * Math.Exp(-Sq(x - cursorX) / (2 * sigmaC * sigmaC));
                b += 0.6 * s._busy * Math.Exp(-Sq(x - sweepX) / (2 * 70 * 70));
                if (burstFade > 0) b += 0.9 * burstFade * Math.Exp(-Sq(Math.Abs(x - cs.X) - burstR) / (2 * 60 * 60));
                b = Math.Clamp(b * dim, 0, 1);
                if (b < 0.015) continue;

                double top = h * (0.04 + 0.22 * h3);
                var rect = new Rect(0, top, 0, h - top);

                dc.PushOpacity(b * 0.35);
                rect.X = x - 20; rect.Width = 40;
                dc.DrawRectangle(ribBrush, null, rect);
                dc.Pop();

                dc.PushOpacity(b * 0.9);
                rect.X = x - 7; rect.Width = 14;
                dc.DrawRectangle(ribBrush, null, rect);
                dc.Pop();
            }
        }

        private static double Sq(double v) => v * v;
        private static double Hash(int n)
        {
            unchecked
            {
                uint x = (uint)n * 747796405u + 2891336453u;
                x = ((x >> (int)((x >> 28) + 4u)) ^ x) * 277803737u;
                x = (x >> 22) ^ x;
                return (x & 0xFFFFFF) / (double)0xFFFFFF;
            }
        }
    }

    // ------------------------------------------------------------------ ESP (рамки и подписи)
    private sealed class EspLayer : FrameworkElement
    {
        private readonly AmbientScene _s;
        private readonly Typeface _mono = new(new FontFamily("Cascadia Mono, Consolas, Courier New"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private readonly System.Collections.Generic.Dictionary<string, FormattedText> _cache = new();
        private Color _ink, _accent;
        private double _dip = 1;

        public EspLayer(AmbientScene s) { _s = s; IsHitTestVisible = false; SnapsToDevicePixels = true; }

        private FormattedText Text(string str)
        {
            if (_cache.TryGetValue(str, out var ft)) return ft;
            if (_cache.Count > 400) _cache.Clear();
            ft = new FormattedText(str, System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _mono, 10, Brushes.White, _dip);
            _cache[str] = ft;
            return ft;
        }

        private static readonly System.Collections.Generic.Dictionary<Color, SolidColorBrush> _brushCache = new();
        private static readonly System.Collections.Generic.Dictionary<(Color, double), Pen> _penCache = new();
        private static readonly System.Collections.Generic.Dictionary<(Color, double), Pen> _dashedPenCache = new();

        private static SolidColorBrush GetCachedBrush(Color col)
        {
            byte qA = (byte)((col.A / 8) * 8);
            var key = Color.FromArgb(qA, col.R, col.G, col.B);
            if (!_brushCache.TryGetValue(key, out var b))
            {
                b = new SolidColorBrush(key);
                b.Freeze();
                _brushCache[key] = b;
            }
            return b;
        }

        private static Pen GetCachedPen(Color col, double thickness, bool dashed = false)
        {
            byte qA = (byte)((col.A / 8) * 8);
            var keyColor = Color.FromArgb(qA, col.R, col.G, col.B);
            var key = (keyColor, thickness);
            if (!dashed)
            {
                if (!_penCache.TryGetValue(key, out var p))
                {
                    p = new Pen(GetCachedBrush(keyColor), thickness);
                    p.Freeze();
                    _penCache[key] = p;
                }
                return p;
            }
            else
            {
                if (!_dashedPenCache.TryGetValue(key, out var p))
                {
                    p = new Pen(GetCachedBrush(keyColor), thickness)
                    {
                        DashStyle = new DashStyle(new double[] { 1.5, 3 }, 0)
                    };
                    p.Freeze();
                    _dashedPenCache[key] = p;
                }
                return p;
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            var s = _s;
            double focus = s._focus;
            if (focus < 0.05) return;
            _dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            _ink = ThemeManager.IsDark ? Color.FromRgb(0xF2, 0xF0, 0xFA) : Color.FromRgb(0x24, 0x22, 0x30);
            _accent = TryFindResource("Color.Spotlight") is Color c0 ? c0 : Color.FromRgb(0xC9, 0xBF, 0xFF);
            double master = focus * (0.45 + 0.55 * s._level);

            for (int i = 0; i < s._cubes.Length; i++)
            {
                var c = s._cubes[i];
                if (!c.BoxVisible) continue;
                bool locked = i == s._lock && s.Mode != "Off";
                var r = c.Box;
                // Захват цели: рамка «съезжается» к кубу
                if (locked && s._lockAge < 0.35)
                {
                    double k = 1 - s._lockAge / 0.35;
                    r.Inflate(18 * k, 18 * k);
                }
                double alpha = master * (locked ? 1.0 : 0.6) * (0.75 + 0.25 * c.LabelFlash);
                var col = locked ? _accent : _ink;

                var thin = GetCachedPen(Color.FromArgb((byte)(alpha * 90), col.R, col.G, col.B), 1);
                var bold = GetCachedPen(Color.FromArgb((byte)(alpha * 235), col.R, col.G, col.B), locked ? 1.6 : 1.2);

                // Тонкая рамка + уголки
                dc.DrawRectangle(null, thin, r);
                double L = Math.Min(10, Math.Min(r.Width, r.Height) / 4);
                void Corner(Point p, double dx, double dy)
                {
                    dc.DrawLine(bold, p, new Point(p.X + dx * L, p.Y));
                    dc.DrawLine(bold, p, new Point(p.X, p.Y + dy * L));
                }
                Corner(r.TopLeft, 1, 1); Corner(r.TopRight, -1, 1); Corner(r.BottomLeft, 1, -1); Corner(r.BottomRight, -1, -1);

                // Пунктир по центру у захваченной цели
                if (locked)
                {
                    var dash = GetCachedPen(Color.FromArgb((byte)(alpha * 160), col.R, col.G, col.B), 1, dashed: true);
                    double cx = r.X + r.Width / 2;
                    dc.DrawLine(dash, new Point(cx, r.Top + 4), new Point(cx, r.Bottom - 4));
                }

                // «Здоровье» слева
                var barBg = GetCachedBrush(Color.FromArgb((byte)(alpha * 50), col.R, col.G, col.B));
                var barFg = GetCachedBrush(Color.FromArgb((byte)(alpha * 220), col.R, col.G, col.B));
                var bar = new Rect(r.Left - 6, r.Top, 2, r.Height);
                dc.DrawRectangle(barBg, null, bar);
                double hh = r.Height * Math.Clamp(c.Health, 0, 1);
                dc.DrawRectangle(barFg, null, new Rect(bar.X, bar.Bottom - hh, 2, hh));

                // Подписи
                dc.PushOpacity(alpha);
                var title = Text(locked ? c.Label + "  [lock]" : c.Label);
                DrawTinted(dc, title, new Point(r.Left, r.Top - title.Height - 2), col);
                var dist = Text($"{c.Distance:0.0}m");
                DrawTinted(dc, dist, new Point(r.Right - dist.Width, r.Bottom + 2), col);
                dc.Pop();
            }
        }

        private static void DrawTinted(DrawingContext dc, FormattedText ft, Point at, Color col)
        {
            ft.SetForegroundBrush(GetCachedBrush(col));
            dc.DrawText(ft, at);
        }
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    private static Color Scale(Color c, double k)
    {
        k = Math.Clamp(k, 0, 1.6);
        return Color.FromRgb((byte)Math.Min(255, c.R * k), (byte)Math.Min(255, c.G * k), (byte)Math.Min(255, c.B * k));
    }
}
