using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace ZapretGUI.Controls;

/// <summary>
/// Процедурный морфинг-фон в стиле световой шелковой ленты (Flowing Luminous Ribbon Wave).
/// Реализует ультра-плавный кинематографичный переход между состояниями (ВЫКЛ / ВКЛ):
/// - При включении: серые компактные волны плавно наливаются высотой, расширяются и окрашиваются в электрический циан и глубокий синий.
/// - При выключении: волны плавно сжимаются по амплитуде и высоте, возвращаясь в сдержанный темный графит.
/// 0 аллокаций памяти в цикле рендеринга (переиспользуются StreamGeometry, перья и буферы).
/// </summary>
public sealed class WaveBackground : FrameworkElement
{
    private const int PointCount = 80;
    private const int StrandCount = 11;
    private const int ParticleCount = 32;
    private const double BreathePeriod = 7.5;

    // Палитра при активной защите по умолчанию (Electric Cyan / Royal Blue)
    public static readonly DependencyProperty OnlineBaseColorProperty = DependencyProperty.Register(
        nameof(OnlineBaseColor), typeof(Color), typeof(WaveBackground),
        new PropertyMetadata(Color.FromRgb(0x1D, 0x4E, 0xD8)));

    public static readonly DependencyProperty OnlineLightColorProperty = DependencyProperty.Register(
        nameof(OnlineLightColor), typeof(Color), typeof(WaveBackground),
        new PropertyMetadata(Color.FromRgb(0x00, 0xD2, 0xFF)));

    public static readonly DependencyProperty OnlineCoreColorProperty = DependencyProperty.Register(
        nameof(OnlineCoreColor), typeof(Color), typeof(WaveBackground),
        new PropertyMetadata(Color.FromRgb(0xE0, 0xF2, 0xFE)));

    // Палитра при выключенной защите (Muted Slate / Dark Graphite)
    private static readonly Color OfflineBase = Color.FromRgb(0x24, 0x30, 0x42);    // #243042 Dark Slate
    private static readonly Color OfflineLight = Color.FromRgb(0x47, 0x55, 0x69);   // #475569 Muted Steel
    private static readonly Color OfflineCore = Color.FromRgb(0x64, 0x74, 0x8B);    // #64748B Slate Core

    public static readonly DependencyProperty IsConnectedProperty = DependencyProperty.Register(
        nameof(IsConnected), typeof(bool), typeof(WaveBackground),
        new PropertyMetadata(false));

    public static readonly DependencyProperty SpeedProperty = DependencyProperty.Register(
        nameof(Speed), typeof(double), typeof(WaveBackground), new PropertyMetadata(0.65d));

    // Преаллоцированные буферы точек и геометрий (0 GC allocs per frame)
    private readonly double[] _topPrimary = new double[PointCount];
    private readonly double[] _bottomPrimary = new double[PointCount];
    private readonly double[] _topSecondary = new double[PointCount];
    private readonly double[] _bottomSecondary = new double[PointCount];
    private readonly double[][] _strandY = new double[StrandCount][];

    private readonly StreamGeometry _primaryRibbonGeo = new();
    private readonly StreamGeometry _secondaryRibbonGeo = new();
    private readonly StreamGeometry[] _strandGeos = new StreamGeometry[StrandCount];

    private readonly Stopwatch _clock = Stopwatch.StartNew();

    // Динамические кисти с изменяемыми цветами без пересоздания объектов
    private readonly RadialGradientBrush _radialGlow;
    private readonly LinearGradientBrush _horizGlow;
    private readonly LinearGradientBrush _primaryFill;
    private readonly LinearGradientBrush _secondaryFill;
    private readonly SolidColorBrush[] _strandBrushes = new SolidColorBrush[StrandCount];
    private readonly Pen[] _strandPens = new Pen[StrandCount];
    private readonly SolidColorBrush _particleBrush;
    private readonly SolidColorBrush _sparkleCoreBrush = new(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _sparkleAuraBrush;
    private readonly Pen _sparkleGlintPen;
    private readonly Pen _sparkleGlintAccentPen;

    private TimeSpan _lastFrame;
    private double _phase;
    private double _progress; // 0.0 = offline (grey, small), 1.0 = online (colored, large)
    private double _smoothedEase;
    private bool _running;

    public WaveBackground()
    {
        SnapsToDevicePixels = true;

        for (int i = 0; i < StrandCount; i++)
        {
            _strandY[i] = new double[PointCount];
            _strandGeos[i] = new StreamGeometry();
        }

        // 0. Кисти эмиссионного свечения (Radiant Ambient Glow)
        _radialGlow = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x50, OfflineCore.R, OfflineCore.G, OfflineCore.B), 0.00),
                new GradientStop(Color.FromArgb(0x2E, OfflineLight.R, OfflineLight.G, OfflineLight.B), 0.35),
                new GradientStop(Color.FromArgb(0x10, OfflineLight.R, OfflineLight.G, OfflineLight.B), 0.70),
                new GradientStop(Color.FromArgb(0x00, OfflineLight.R, OfflineLight.G, OfflineLight.B), 1.00)
            }
        };

        _horizGlow = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x00, OfflineLight.R, OfflineLight.G, OfflineLight.B), 0.00),
                new GradientStop(Color.FromArgb(0x1C, OfflineLight.R, OfflineLight.G, OfflineLight.B), 0.50),
                new GradientStop(Color.FromArgb(0x00, OfflineLight.R, OfflineLight.G, OfflineLight.B), 1.00)
            }
        };

        // 1. Инициализация первичного градиента ленты
        _primaryFill = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0xAA, OfflineLight.R, OfflineLight.G, OfflineLight.B), 0.00),
                new GradientStop(Color.FromArgb(0x65, OfflineLight.R, OfflineLight.G, OfflineLight.B), 0.12),
                new GradientStop(Color.FromArgb(0x38, OfflineBase.R, OfflineBase.G, OfflineBase.B), 0.32),
                new GradientStop(Color.FromArgb(0x18, OfflineBase.R, OfflineBase.G, OfflineBase.B), 0.60),
                new GradientStop(Color.FromArgb(0x06, OfflineBase.R, OfflineBase.G, OfflineBase.B), 0.85),
                new GradientStop(Color.FromArgb(0x00, OfflineBase.R, OfflineBase.G, OfflineBase.B), 1.00)
            }
        };

        // 2. Инициализация вторичного градиента горизонта
        _secondaryFill = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x28, OfflineBase.R, OfflineBase.G, OfflineBase.B), 0.00),
                new GradientStop(Color.FromArgb(0x10, OfflineBase.R, OfflineBase.G, OfflineBase.B), 0.45),
                new GradientStop(Color.FromArgb(0x00, OfflineBase.R, OfflineBase.G, OfflineBase.B), 1.00)
            }
        };

        // 3. Кисти и перья для частиц и блёсток (Sparkle Glitter System)
        _particleBrush = new SolidColorBrush(Color.FromArgb(0x85, OfflineLight.R, OfflineLight.G, OfflineLight.B));
        _sparkleAuraBrush = new SolidColorBrush(Color.FromArgb(0x40, OfflineLight.R, OfflineLight.G, OfflineLight.B));
        _sparkleGlintPen = new Pen(new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF)), 1.2d)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        _sparkleGlintPen.Freeze();
        _sparkleGlintAccentPen = new Pen(_particleBrush, 1.0d)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };

        // 4. Перья для 11 струн
        int coreIndex = StrandCount / 2;
        for (int i = 0; i < StrandCount; i++)
        {
            double dist = Math.Abs(i - coreIndex) / (double)coreIndex;
            double thickness = (i == coreIndex) ? 1.6d : Math.Max(0.55d, 1.05d - 0.45d * dist);
            byte alpha = (i == coreIndex) ? (byte)0xE0 : (byte)(0xB0 * (1.0d - 0.45d * dist));

            var brush = new SolidColorBrush(Color.FromArgb(alpha, OfflineLight.R, OfflineLight.G, OfflineLight.B));
            _strandBrushes[i] = brush;

            var pen = new Pen(brush, thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            _strandPens[i] = pen;
        }

        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) Start();
            else Stop();
        };
    }

    public bool IsConnected
    {
        get => (bool)GetValue(IsConnectedProperty);
        set => SetValue(IsConnectedProperty, value);
    }

    public Color OnlineBaseColor
    {
        get => (Color)GetValue(OnlineBaseColorProperty);
        set => SetValue(OnlineBaseColorProperty, value);
    }

    public Color OnlineLightColor
    {
        get => (Color)GetValue(OnlineLightColorProperty);
        set => SetValue(OnlineLightColorProperty, value);
    }

    public Color OnlineCoreColor
    {
        get => (Color)GetValue(OnlineCoreColorProperty);
        set => SetValue(OnlineCoreColorProperty, value);
    }

    public double Speed
    {
        get => (double)GetValue(SpeedProperty);
        set => SetValue(SpeedProperty, value);
    }

    private bool _isPaused;
    public bool IsPaused => _isPaused;

    public void PauseAnimation()
    {
        _isPaused = true;
    }

    public void ResumeAnimation()
    {
        if (_isPaused)
        {
            _isPaused = false;
            _lastFrame = _clock.Elapsed;
        }
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _isPaused = false;
        _lastFrame = _clock.Elapsed;
        CompositionTarget.Rendering += OnFrame;
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (_isPaused) return;

        TimeSpan now = _clock.Elapsed;
        double dt = (now - _lastFrame).TotalSeconds;
        if (dt < 0.015) return; // Throttle to ~60 FPS
        _lastFrame = now;
        if (dt <= 0 || dt > 0.2) dt = 0.016;

        // Плавная интерполяция состояния (0.0 = OFF, 1.0 = ON)
        double targetProgress = IsConnected ? 1.0d : 0.0d;
        double lerpFactor = Math.Clamp(dt * 3.2d, 0.0d, 1.0d);
        _progress += (targetProgress - _progress) * lerpFactor;

        // Квинтический SmoothStep для бархатно-плавного нарастания и затухания
        double p = Math.Clamp(_progress, 0.0d, 1.0d);
        _smoothedEase = p * p * p * (p * (p * 6.0d - 15.0d) + 10.0d);

        // Обновление палитры (интерполяция RGB без аллокаций)
        UpdateDynamicPalette(_smoothedEase);

        // Плавное продвижение фазы волны
        _phase += dt * (0.28d + 0.38d * _smoothedEase) * Speed;

        // Запрос перерисовки
        InvalidateVisual();
    }

    private void UpdateDynamicPalette(double ease)
    {
        Color curBase = LerpColor(OfflineBase, OnlineBaseColor, ease);
        Color curLight = LerpColor(OfflineLight, OnlineLightColor, ease);
        Color curCore = LerpColor(OfflineCore, OnlineCoreColor, ease);

        // Обновление градиента основной ленты
        _primaryFill.GradientStops[0].Color = Color.FromArgb(0xAA, curLight.R, curLight.G, curLight.B);
        _primaryFill.GradientStops[1].Color = Color.FromArgb(0x65, curLight.R, curLight.G, curLight.B);
        _primaryFill.GradientStops[2].Color = Color.FromArgb(0x38, curBase.R, curBase.G, curBase.B);
        _primaryFill.GradientStops[3].Color = Color.FromArgb(0x18, curBase.R, curBase.G, curBase.B);
        _primaryFill.GradientStops[4].Color = Color.FromArgb(0x06, curBase.R, curBase.G, curBase.B);
        _primaryFill.GradientStops[5].Color = Color.FromArgb(0x00, curBase.R, curBase.G, curBase.B);

        // Обновление вторичного градиента горизонта
        _secondaryFill.GradientStops[0].Color = Color.FromArgb(0x28, curBase.R, curBase.G, curBase.B);
        _secondaryFill.GradientStops[1].Color = Color.FromArgb(0x10, curBase.R, curBase.G, curBase.B);
        _secondaryFill.GradientStops[2].Color = Color.FromArgb(0x00, curBase.R, curBase.G, curBase.B);

        // Обновление кистей эмиссионного свечения
        _radialGlow.GradientStops[0].Color = Color.FromArgb(0x60, curCore.R, curCore.G, curCore.B);
        _radialGlow.GradientStops[1].Color = Color.FromArgb(0x38, curLight.R, curLight.G, curLight.B);
        _radialGlow.GradientStops[2].Color = Color.FromArgb(0x15, curLight.R, curLight.G, curLight.B);
        _radialGlow.GradientStops[3].Color = Color.FromArgb(0x00, curLight.R, curLight.G, curLight.B);

        _horizGlow.GradientStops[0].Color = Color.FromArgb(0x00, curLight.R, curLight.G, curLight.B);
        _horizGlow.GradientStops[1].Color = Color.FromArgb(0x22, curLight.R, curLight.G, curLight.B);
        _horizGlow.GradientStops[2].Color = Color.FromArgb(0x00, curLight.R, curLight.G, curLight.B);

        // Обновление частиц и блёсток
        _particleBrush.Color = Color.FromArgb(0x85, curLight.R, curLight.G, curLight.B);
        _sparkleAuraBrush.Color = Color.FromArgb(0x55, curLight.R, curLight.G, curLight.B);

        // Обновление 11 струн
        int coreIndex = StrandCount / 2;
        for (int i = 0; i < StrandCount; i++)
        {
            double dist = Math.Abs(i - coreIndex) / (double)coreIndex;
            Color strokeColor;
            byte alpha;

            if (i == coreIndex)
            {
                strokeColor = curCore;
                alpha = 0xE0;
            }
            else
            {
                strokeColor = dist < 0.5d ? curLight : curBase;
                alpha = (byte)(0xB0 * (1.0d - 0.45d * dist));
            }

            _strandBrushes[i].Color = Color.FromArgb(alpha, strokeColor.R, strokeColor.G, strokeColor.B);
        }
    }

    private static Color LerpColor(Color c1, Color c2, double t)
    {
        byte r = (byte)(c1.R + (c2.R - c1.R) * t);
        byte g = (byte)(c1.G + (c2.G - c1.G) * t);
        byte b = (byte)(c1.B + (c2.B - c1.B) * t);
        return Color.FromRgb(r, g, b);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 10 || h < 10) return;

        double ease = _smoothedEase;
        double time = _clock.Elapsed.TotalSeconds;

        // Плавное дыхание амплитуды волны
        double breathe = 0.90d + 0.10d * Math.Sin(2.0d * Math.PI * time / BreathePeriod);
        // Деликатное вертикальное покачивание (bobbing)
        double bob = h * 0.008d * Math.Sin(2.0d * Math.PI * time / (BreathePeriod * 0.65d));

        double centerY = h * 0.44d + bob;

        // Точная динамика: когда выключено — волна компактнее (0.038h),
        // когда включено — плавно увеличивается до (0.072h) и распускается по вертикали!
        double baseAmp = h * (0.038d + 0.034d * ease) * breathe;
        double step = w / (PointCount - 1.0d);
        double t = _phase;

        int coreIndex = StrandCount / 2;

        // 0. ЭМИССИОННЫЙ ПУЛЬСИРУЮЩИЙ СВЕТОВОЙ ОРЕОЛ (Pulsing Radiant Ambient Glow)
        // Создает живое мягкое свечение / bloom, излучающее свет в такт работе защиты
        double glowPulseBreathe = 0.50d + 0.50d * Math.Sin(2.0d * Math.PI * time / BreathePeriod);
        double glowPulseRhythm = 0.50d + 0.50d * Math.Sin(time * 2.2d);
        double glowEnergy = (0.28d + 0.22d * glowPulseBreathe + 0.12d * glowPulseRhythm) * ease;

        if (glowEnergy > 0.02d)
        {
            // Главный центр свечения, плавно скользящий по гребню волны
            double gX = w * (0.44d + 0.16d * Math.Sin(time * 0.40d));
            double gY = centerY + h * 0.02d;
            double gRadiusX = w * (0.44d + 0.08d * glowPulseBreathe);
            double gRadiusY = h * (0.26d + 0.06d * glowPulseBreathe);

            dc.PushOpacity(Math.Min(1.0d, glowEnergy));
            dc.DrawEllipse(_radialGlow, null, new Point(gX, gY), gRadiusX, gRadiusY);

            // Вторичный горизонтальный луч свечения вдоль линии горизонта ленты
            dc.DrawRectangle(_horizGlow, null, new Rect(0, centerY - h * 0.16d, w, h * 0.32d));
            dc.Pop();
        }

        // 1. ВТОРИЧНАЯ ФОНОВАЯ ЛЕНТА (Deep Horizon Ribbon)
        double secCenter = centerY - h * 0.035d;
        double secAmp = baseAmp * (0.35d + 0.15d * ease);
        double secFreq = 1.85d;
        double secPhase = t * 0.70d + 2.6d;
        double secBody = h * (0.09d + 0.08d * ease);

        for (int p = 0; p < PointCount; p++)
        {
            double a = 2.0d * Math.PI * (p / (double)(PointCount - 1));
            double y = secCenter
                     + secAmp * 1.00d * Math.Sin(a * secFreq + secPhase)
                     + secAmp * 0.40d * Math.Sin(a * secFreq * 2.1d - secPhase * 1.3d + 1.2d);
            _topSecondary[p] = y;
            _bottomSecondary[p] = y + secBody;
        }

        using (StreamGeometryContext ctx = _secondaryRibbonGeo.Open())
        {
            ctx.BeginFigure(new Point(0, _topSecondary[0]), true, true);
            for (int p = 1; p < PointCount; p++) ctx.LineTo(new Point(step * p, _topSecondary[p]), true, false);
            for (int p = PointCount - 1; p >= 0; p--) ctx.LineTo(new Point(step * p, _bottomSecondary[p]), true, false);
        }
        dc.PushOpacity(0.20d + 0.15d * ease);
        dc.DrawGeometry(_secondaryFill, null, _secondaryRibbonGeo);
        dc.Pop();

        // 2. ОСНОВНАЯ ОБЪЕМНАЯ ЛЕНТА (Primary Translucent Ribbon)
        // Высота ленты расширяется от 0.13h до 0.24h при включении
        double priBody = h * (0.13d + 0.11d * ease);
        for (int p = 0; p < PointCount; p++)
        {
            double a = 2.0d * Math.PI * (p / (double)(PointCount - 1));
            double y = centerY
                     + baseAmp * 1.00d * Math.Sin(a * 1.38d + t)
                     + baseAmp * 0.40d * Math.Sin(a * 2.90d - t * 1.40d + 1.5d)
                     + baseAmp * 0.15d * Math.Sin(a * 5.10d + t * 2.05d + 0.7d);
            _topPrimary[p] = y;
            _bottomPrimary[p] = y + priBody;
        }

        using (StreamGeometryContext ctx = _primaryRibbonGeo.Open())
        {
            ctx.BeginFigure(new Point(0, _topPrimary[0]), true, true);
            for (int p = 1; p < PointCount; p++) ctx.LineTo(new Point(step * p, _topPrimary[p]), true, false);
            for (int p = PointCount - 1; p >= 0; p--) ctx.LineTo(new Point(step * p, _bottomPrimary[p]), true, false);
        }
        dc.PushOpacity(0.35d + 0.35d * ease);
        dc.DrawGeometry(_primaryFill, null, _primaryRibbonGeo);
        dc.Pop();

        // 3. 11 ПРОЦЕДУРНЫХ ЛИНИЙ / СТРУН (Multi-Strand Ribbon Layer)
        // Раскрытие веера струн пропорционально ease
        double vSpacing = h * (0.010d + 0.012d * ease);

        for (int s = 0; s < StrandCount; s++)
        {
            double rel = (s - coreIndex) / (double)coreIndex; // -1.0 .. +1.0
            double strandLag = rel * 0.38d;
            double strandPhase = t * (1.0d - 0.08d * Math.Abs(rel)) - strandLag;
            double strandFreq = 1.35d + 0.14d * Math.Sin(s * 1.8d) + 0.05d * rel;
            double strandAmp = baseAmp * (0.90d + 0.10d * Math.Cos(s * 1.1d)) * (1.0d - 0.20d * Math.Abs(rel));
            double vOffset = rel * vSpacing + (h * 0.004d) * Math.Sin(t * 0.4d + s * 0.9d);

            for (int p = 0; p < PointCount; p++)
            {
                double a = 2.0d * Math.PI * (p / (double)(PointCount - 1));
                double y = centerY + vOffset
                         + strandAmp * 1.00d * Math.Sin(a * strandFreq + strandPhase)
                         + strandAmp * 0.38d * Math.Sin(a * strandFreq * 2.12d - strandPhase * 1.32d + 1.4d)
                         + strandAmp * 0.14d * Math.Sin(a * strandFreq * 4.20d + strandPhase * 1.90d + 0.6d);
                _strandY[s][p] = y;
            }

            using (StreamGeometryContext ctx = _strandGeos[s].Open())
            {
                ctx.BeginFigure(new Point(0, _strandY[s][0]), false, false);
                for (int p = 1; p < PointCount; p++)
                {
                    ctx.LineTo(new Point(step * p, _strandY[s][p]), true, false);
                }
            }

            double strandOpacity = (s == coreIndex) ? 0.90d : (0.68d - 0.30d * Math.Abs(rel));
            dc.PushOpacity(strandOpacity * (0.42d + 0.58d * ease));
            dc.DrawGeometry(null, _strandPens[s], _strandGeos[s]);
            dc.Pop();
        }

        // 4. МЕРЦАЮЩИЕ ИСКРЫ И БЛЁСТКИ (Sparkling Diamonds & Cross-Flare Glitter)
        // Блёстки органично распределены по шелковым лентам, мерцают и искрятся
        double sparkleBaseEase = 0.35d + 0.65d * ease;
        for (int i = 0; i < ParticleCount; i++)
        {
            double seed = (i * 0.03125d + 0.015d);
            double pxNorm = (seed + t * 0.012d * ((i % 4) + 1) * 0.75d) % 1.0d;
            double px = pxNorm * w;

            // Распределяем блёстки по разным слоям и струнам ленты
            int strandIdx = i % StrandCount;
            int pIndex = Math.Clamp((int)(pxNorm * (PointCount - 1)), 0, PointCount - 1);
            double waveY = _strandY[strandIdx][pIndex];
            double py = waveY + Math.Sin(t * 0.8d + i * 2.3d) * (h * 0.018d);

            // Острое мерцание (Twinkle shimmer) с эффектом вспышки алмазной грани
            double rawTwinkle = Math.Sin(t * 2.6d + i * 1.85d);
            double twinkle = Math.Pow(Math.Max(0.0d, rawTwinkle), 3.5d); // резкий блеск

            double partOpacity = (0.22d + 0.78d * twinkle) * sparkleBaseEase;
            if (partOpacity <= 0.05d) continue;

            dc.PushOpacity(Math.Min(1.0d, partOpacity));

            // Аура сияния вокруг блёстки
            double auraR = 3.0d + 4.5d * twinkle;
            dc.DrawEllipse(_sparkleAuraBrush, null, new Point(px, py), auraR, auraR);

            // Яркое белое ядро алмазной блёстки
            double coreR = 0.9d + 1.1d * twinkle;
            dc.DrawEllipse(_sparkleCoreBrush, null, new Point(px, py), coreR, coreR);

            // Четырехконечный луч-вспышка (4-point cross star flare) при активном мерцании
            if (twinkle > 0.22d)
            {
                double flare = 2.5d + 5.5d * twinkle;
                // Основной белый крест-лучик
                dc.DrawLine(_sparkleGlintPen, new Point(px - flare, py), new Point(px + flare, py));
                dc.DrawLine(_sparkleGlintPen, new Point(px, py - flare), new Point(px, py + flare));

                // Диагональный лазурный микро-блик при максимальной вспышке
                if (twinkle > 0.65d)
                {
                    double diag = flare * 0.45d;
                    dc.DrawLine(_sparkleGlintAccentPen, new Point(px - diag, py - diag), new Point(px + diag, py + diag));
                    dc.DrawLine(_sparkleGlintAccentPen, new Point(px - diag, py + diag), new Point(px + diag, py - diag));
                }
            }

            dc.Pop();
        }
    }
}
