using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Pen = System.Windows.Media.Pen;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;

namespace ZapretGUI.Controls;

/// <summary>
/// Подсветка границ карточки, следующая за курсором (spotlight).
/// Рисуется в AdornerLayer поверх карточки, поэтому не трогает её BorderBrush/Background
/// и не конфликтует с DynamicResource. Включается attached-свойством и глобальным флагом.
/// </summary>
public static class CardSpotlight
{
    /// <summary>Глобальный выключатель (настройка «Подсветка карточек»).</summary>
    public static bool GloballyEnabled { get; set; } = true;

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(CardSpotlight), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(SpotState), typeof(CardSpotlight), new PropertyMetadata(null));

    private sealed class SpotState
    {
        public SpotAdorner? Glow;
        public SpotAdorner? Edge;
        public AdornerLayer? Layer;
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        if ((bool)e.NewValue)
        {
            fe.MouseEnter += OnEnter;
            fe.MouseMove += OnMove;
            fe.MouseLeave += OnLeave;
            fe.Unloaded += OnUnloaded;
        }
        else
        {
            fe.MouseEnter -= OnEnter;
            fe.MouseMove -= OnMove;
            fe.MouseLeave -= OnLeave;
            fe.Unloaded -= OnUnloaded;
            Detach(fe);
        }
    }

    private static void OnEnter(object sender, MouseEventArgs e)
    {
        if (!GloballyEnabled || sender is not FrameworkElement fe) return;
        var layer = AdornerLayer.GetAdornerLayer(fe);
        if (layer == null) return;

        var state = (SpotState?)fe.GetValue(StateProperty);
        if (state == null || state.Layer != layer)
        {
            Detach(fe);
            state = new SpotState
            {
                Layer = layer,
                Glow = new SpotAdorner(fe, soft: true),
                Edge = new SpotAdorner(fe, soft: false)
            };
            layer.Add(state.Glow);
            layer.Add(state.Edge);
            fe.SetValue(StateProperty, state);
        }

        var pos = e.GetPosition(fe);
        foreach (var a in new[] { state.Glow!, state.Edge! })
        {
            a.Position = pos;
            a.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
        }
    }

    private static void OnMove(object sender, MouseEventArgs e)
    {
        if (!GloballyEnabled || sender is not FrameworkElement fe) return;
        var state = (SpotState?)fe.GetValue(StateProperty);
        if (state == null) return;
        var pos = e.GetPosition(fe);
        state.Glow!.Position = pos;
        state.Edge!.Position = pos;
    }

    private static void OnLeave(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        var state = (SpotState?)fe.GetValue(StateProperty);
        if (state == null) return;
        foreach (var a in new[] { state.Glow!, state.Edge! })
            a.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(260)));
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe) Detach(fe);
    }

    private static void Detach(FrameworkElement fe)
    {
        if (fe.GetValue(StateProperty) is not SpotState state) return;
        try
        {
            if (state.Glow != null) state.Layer?.Remove(state.Glow);
            if (state.Edge != null) state.Layer?.Remove(state.Edge);
        }
        catch { }
        fe.ClearValue(StateProperty);
    }

    private sealed class SpotAdorner : Adorner
    {
        private readonly bool _soft;
        private Point _position;
        private RadialGradientBrush? _fillBrush;
        private RadialGradientBrush? _strokeBrush;
        private Pen? _pen;
        private Color _cachedAccent;

        public SpotAdorner(UIElement adorned, bool soft) : base(adorned)
        {
            _soft = soft;
            IsHitTestVisible = false;
            Opacity = 0;
            if (soft)
                Effect = new BlurEffect { Radius = 14, RenderingBias = RenderingBias.Performance };
        }

        public Point Position
        {
            get => _position;
            set
            {
                _position = value;
                if (_fillBrush != null)
                {
                    _fillBrush.Center = value;
                    _fillBrush.GradientOrigin = value;
                }
                if (_strokeBrush != null)
                {
                    _strokeBrush.Center = value;
                    _strokeBrush.GradientOrigin = value;
                }
                InvalidateVisual();
            }
        }

        private RadialGradientBrush CreateBrush(double r, double alpha, Color accent)
        {
            var brush = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = _position,
                GradientOrigin = _position,
                RadiusX = r,
                RadiusY = r
            };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(alpha * 255), accent.R, accent.G, accent.B), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1));
            return brush;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var fe = (FrameworkElement)AdornedElement;
            var size = fe.RenderSize;
            if (size.Width < 2 || size.Height < 2) return;

            double radius = fe is Border b ? b.CornerRadius.TopLeft : 10;
            var accent = fe.TryFindResource("Color.Spotlight") is Color c ? c
                : fe.TryFindResource("Color.Accent") is Color c2 ? c2 : Color.FromRgb(0xD9, 0xD2, 0xFF);

            if (_strokeBrush == null || _cachedAccent != accent)
            {
                _cachedAccent = accent;
                if (_soft)
                {
                    _fillBrush = CreateBrush(240, 0.06, accent);
                    _strokeBrush = CreateBrush(180, 0.35, accent);
                    _pen = new Pen(_strokeBrush, 4);
                }
                else
                {
                    _fillBrush = null;
                    _strokeBrush = CreateBrush(150, 0.8, accent);
                    _pen = new Pen(_strokeBrush, 1);
                }
            }

            var rect = new Rect(0.5, 0.5, size.Width - 1, size.Height - 1);
            if (_soft)
            {
                dc.DrawRoundedRectangle(_fillBrush, null, rect, radius, radius);
                dc.DrawRoundedRectangle(null, _pen, rect, radius, radius);
            }
            else
            {
                dc.DrawRoundedRectangle(null, _pen, rect, radius, radius);
            }
        }
    }
}
