using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UserControl = System.Windows.Controls.UserControl;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Brush = System.Windows.Media.Brush;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace ZapretGUI.Controls;

public partial class ColorPickerControl : UserControl
{
    private static readonly Regex HexRegex = new(@"^#?([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$", RegexOptions.Compiled);

    public static readonly DependencyProperty SelectedColorHexProperty = DependencyProperty.Register(
        nameof(SelectedColorHex), typeof(string), typeof(ColorPickerControl),
        new FrameworkPropertyMetadata("#070B14", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedColorHexChanged));

    public static readonly DependencyProperty DefaultColorHexProperty = DependencyProperty.Register(
        nameof(DefaultColorHex), typeof(string), typeof(ColorPickerControl),
        new PropertyMetadata("#070B14"));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ColorPickerControl),
        new PropertyMetadata("ЦВЕТ", OnTitleChanged));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(ColorPickerControl),
        new PropertyMetadata("Настройка цвета", OnDescriptionChanged));

    public static readonly DependencyProperty PresetColorsProperty = DependencyProperty.Register(
        nameof(PresetColors), typeof(IEnumerable<string>), typeof(ColorPickerControl),
        new PropertyMetadata(null, OnPresetColorsChanged));

    public static readonly DependencyProperty RecentColorsProperty = DependencyProperty.Register(
        nameof(RecentColors), typeof(ObservableCollection<string>), typeof(ColorPickerControl),
        new PropertyMetadata(null, OnRecentColorsChanged));

    public string SelectedColorHex
    {
        get => (string)GetValue(SelectedColorHexProperty);
        set => SetValue(SelectedColorHexProperty, value);
    }

    public string DefaultColorHex
    {
        get => (string)GetValue(DefaultColorHexProperty);
        set => SetValue(DefaultColorHexProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public IEnumerable<string>? PresetColors
    {
        get => (IEnumerable<string>?)GetValue(PresetColorsProperty);
        set => SetValue(PresetColorsProperty, value);
    }

    public ObservableCollection<string>? RecentColors
    {
        get => (ObservableCollection<string>?)GetValue(RecentColorsProperty);
        set => SetValue(RecentColorsProperty, value);
    }

    // Single source of truth: HSV
    private double _h = 220; // 0..360
    private double _s = 0.65; // 0..1
    private double _v = 0.1;  // 0..1
    private bool _isUpdatingInternal;
    private bool _isDraggingSv;
    private bool _isDraggingHue;

    public ColorPickerControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdateMarkerPositions();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        TxtTitle.Text = Title;
        TxtDesc.Text = Description;
        RebuildPresetSwatches();
        RebuildRecentSwatches();
        ApplyHexToHsv(SelectedColorHex, notifyBinding: false);
    }

    private static void OnTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPickerControl c && e.NewValue is string s)
        {
            c.TxtTitle.Text = s;
        }
    }

    private static void OnDescriptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPickerControl c && e.NewValue is string s)
        {
            c.TxtDesc.Text = s;
        }
    }

    private static void OnPresetColorsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPickerControl c)
        {
            c.RebuildPresetSwatches();
        }
    }

    private static void OnRecentColorsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPickerControl c)
        {
            if (e.OldValue is ObservableCollection<string> oldCol)
            {
                oldCol.CollectionChanged -= c.OnRecentsCollectionChanged;
            }
            if (e.NewValue is ObservableCollection<string> newCol)
            {
                newCol.CollectionChanged += c.OnRecentsCollectionChanged;
            }
            c.RebuildRecentSwatches();
        }
    }

    private void OnRecentsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildRecentSwatches();
    }

    private static void OnSelectedColorHexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPickerControl c && !c._isUpdatingInternal && e.NewValue is string hex)
        {
            c.ApplyHexToHsv(hex, notifyBinding: false);
        }
    }

    private void ApplyHexToHsv(string input, bool notifyBinding = true)
    {
        if (!TryParseColor(input, out Color col, out string canonicalHex)) return;

        RgbToHsv(col, out _h, out _s, out _v);
        UpdateHsvUI(updateHexInput: true, notifyBinding: notifyBinding);
    }

    private void UpdateHsvUI(bool updateHexInput = true, bool notifyBinding = true)
    {
        Color pureHue = HsvToRgb(_h, 1.0, 1.0);
        PureHueBrush.Color = pureHue;

        Color currentColor = HsvToRgb(_h, _s, _v);
        BadgeColorBrush.Color = currentColor;

        string canonicalHex = $"#{currentColor.R:X2}{currentColor.G:X2}{currentColor.B:X2}";

        if (updateHexInput)
        {
            TbHex.Text = canonicalHex;
            HexBorder.BorderBrush = (TryFindResource("Brush.BorderHover") as Brush) ?? new SolidColorBrush(Color.FromRgb(0x1E, 0x35, 0x57));
        }

        UpdateMarkerPositions();

        if (notifyBinding)
        {
            _isUpdatingInternal = true;
            try
            {
                SelectedColorHex = canonicalHex;
            }
            finally
            {
                _isUpdatingInternal = false;
            }
        }
    }

    private void UpdateMarkerPositions()
    {
        if (SvPlane.ActualWidth > 0 && SvPlane.ActualHeight > 0)
        {
            double markerX = Math.Clamp(_s * SvPlane.ActualWidth, 0, SvPlane.ActualWidth);
            double markerY = Math.Clamp((1.0 - _v) * SvPlane.ActualHeight, 0, SvPlane.ActualHeight);
            Canvas.SetLeft(SvMarker, markerX);
            Canvas.SetTop(SvMarker, markerY);
        }

        if (HuePlane.ActualWidth > 0)
        {
            double hueX = Math.Clamp((_h / 360.0) * HuePlane.ActualWidth, 0, HuePlane.ActualWidth);
            Canvas.SetLeft(HueMarker, hueX);
        }
    }

    // --- Saturation / Value Canvas Mouse Dragging ---
    private void SvPlane_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        _isDraggingSv = true;
        SvPlane.CaptureMouse();
        UpdateSvFromMouse(e.GetPosition(SvPlane));
    }

    private void SvPlane_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingSv) return;
        UpdateSvFromMouse(e.GetPosition(SvPlane));
    }

    private void SvPlane_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingSv) return;
        _isDraggingSv = false;
        SvPlane.ReleaseMouseCapture();
        UpdateSvFromMouse(e.GetPosition(SvPlane));
        RecordCurrentToRecent();
    }

    private void UpdateSvFromMouse(Point pos)
    {
        double w = SvPlane.ActualWidth;
        double h = SvPlane.ActualHeight;
        if (w <= 0 || h <= 0) return;

        _s = Math.Clamp(pos.X / w, 0.0, 1.0);
        _v = Math.Clamp(1.0 - (pos.Y / h), 0.0, 1.0);

        UpdateHsvUI(updateHexInput: true, notifyBinding: true);
    }

    // --- Hue Spectrum Slider Mouse Dragging ---
    private void HuePlane_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        _isDraggingHue = true;
        HuePlane.CaptureMouse();
        UpdateHueFromMouse(e.GetPosition(HuePlane));
    }

    private void HuePlane_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingHue) return;
        UpdateHueFromMouse(e.GetPosition(HuePlane));
    }

    private void HuePlane_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingHue) return;
        _isDraggingHue = false;
        HuePlane.ReleaseMouseCapture();
        UpdateHueFromMouse(e.GetPosition(HuePlane));
        RecordCurrentToRecent();
    }

    private void UpdateHueFromMouse(Point pos)
    {
        double w = HuePlane.ActualWidth;
        if (w <= 0) return;

        _h = Math.Clamp((pos.X / w) * 360.0, 0.0, 359.99);
        UpdateHsvUI(updateHexInput: true, notifyBinding: true);
    }

    // --- Hex Field Input & Validation ---
    private void TbHex_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ValidateAndApplyHexInput();
            Keyboard.ClearFocus();
            RecordCurrentToRecent();
            e.Handled = true;
        }
    }

    private void TbHex_LostFocus(object sender, RoutedEventArgs e)
    {
        ValidateAndApplyHexInput();
        RecordCurrentToRecent();
    }

    private void ValidateAndApplyHexInput()
    {
        string text = TbHex.Text?.Trim() ?? string.Empty;
        if (TryParseColor(text, out Color col, out string canonicalHex))
        {
            HexBorder.BorderBrush = (TryFindResource("Brush.BorderHover") as Brush) ?? new SolidColorBrush(Color.FromRgb(0x1E, 0x35, 0x57));
            RgbToHsv(col, out _h, out _s, out _v);
            UpdateHsvUI(updateHexInput: true, notifyBinding: true);
        }
        else
        {
            // Highlight red on invalid input
            HexBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
            // Revert back to canonical current color without breaking state
            Color cur = HsvToRgb(_h, _s, _v);
            TbHex.Text = $"#{cur.R:X2}{cur.G:X2}{cur.B:X2}";
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                HexBorder.BorderBrush = (TryFindResource("Brush.BorderHover") as Brush) ?? new SolidColorBrush(Color.FromRgb(0x1E, 0x35, 0x57));
            };
            timer.Start();
        }
    }

    // --- Reset Button ---
    private void BtnReset_Click(object sender, RoutedEventArgs e)
    {
        string def = string.IsNullOrWhiteSpace(DefaultColorHex) ? "#070B14" : DefaultColorHex;
        ApplyHexToHsv(def, notifyBinding: true);
        RecordCurrentToRecent();
    }

    // --- Toggle Palette Expander ---
    private void TogglePalette_Click(object sender, RoutedEventArgs e)
    {
        bool isOpen = TogglePalette.IsChecked == true;
        PalettePanel.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
        if (isOpen)
        {
            Dispatcher.BeginInvoke(new Action(UpdateMarkerPositions), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    // --- Presets & Recents Rendering ---
    private void RebuildPresetSwatches()
    {
        PanelPresets.Children.Clear();
        if (PresetColors == null) return;

        foreach (var hex in PresetColors)
        {
            if (TryParseColor(hex, out Color col, out string canon))
            {
                var btn = CreateSwatchButton(canon, col);
                PanelPresets.Children.Add(btn);
            }
        }
    }

    private void RebuildRecentSwatches()
    {
        PanelRecents.Children.Clear();
        if (RecentColors == null) return;

        foreach (var hex in RecentColors)
        {
            if (TryParseColor(hex, out Color col, out string canon))
            {
                var btn = CreateSwatchButton(canon, col);
                PanelRecents.Children.Add(btn);
            }
        }
    }

    private Button CreateSwatchButton(string hex, Color col)
    {
        var btn = new Button
        {
            ToolTip = hex,
            Background = new SolidColorBrush(col),
            Style = (Style)FindResource("SwatchButtonStyle")
        };
        btn.Click += (_, _) =>
        {
            ApplyHexToHsv(hex, notifyBinding: true);
            RecordCurrentToRecent();
        };
        return btn;
    }

    private void RecordCurrentToRecent()
    {
        if (RecentColors == null) return;

        Color cur = HsvToRgb(_h, _s, _v);
        string hex = $"#{cur.R:X2}{cur.G:X2}{cur.B:X2}";

        if (RecentColors.Contains(hex))
        {
            RecentColors.Remove(hex);
        }
        RecentColors.Insert(0, hex);

        while (RecentColors.Count > 8)
        {
            RecentColors.RemoveAt(RecentColors.Count - 1);
        }
    }

    // --- HSV <-> RGB Math Helpers ---
    public static Color HsvToRgb(double h, double s, double v)
    {
        h = (h % 360.0 + 360.0) % 360.0;
        s = Math.Clamp(s, 0.0, 1.0);
        v = Math.Clamp(v, 0.0, 1.0);

        double c = v * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = v - c;

        double rPrime = 0, gPrime = 0, bPrime = 0;
        if (h < 60) { rPrime = c; gPrime = x; bPrime = 0; }
        else if (h < 120) { rPrime = x; gPrime = c; bPrime = 0; }
        else if (h < 180) { rPrime = 0; gPrime = c; bPrime = x; }
        else if (h < 240) { rPrime = 0; gPrime = x; bPrime = c; }
        else if (h < 300) { rPrime = x; gPrime = 0; bPrime = c; }
        else { rPrime = c; gPrime = 0; bPrime = x; }

        byte r = (byte)Math.Clamp((int)Math.Round((rPrime + m) * 255), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round((gPrime + m) * 255), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round((bPrime + m) * 255), 0, 255);
        return Color.FromRgb(r, g, b);
    }

    public static void RgbToHsv(Color color, out double h, out double s, out double v)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        if (delta == 0) h = 0;
        else if (max == r) h = 60.0 * (((g - b) / delta) % 6.0);
        else if (max == g) h = 60.0 * (((b - r) / delta) + 2.0);
        else h = 60.0 * (((r - g) / delta) + 4.0);
        if (h < 0) h += 360.0;

        s = (max == 0) ? 0 : delta / max;
        v = max;
    }

    public static bool TryParseColor(string? input, out Color color, out string canonicalHex)
    {
        color = Colors.Transparent;
        canonicalHex = string.Empty;
        if (string.IsNullOrWhiteSpace(input)) return false;

        string clean = input.Trim();
        if (!clean.StartsWith('#')) clean = "#" + clean;

        if (!HexRegex.IsMatch(clean)) return false;

        string hexDigits = clean.TrimStart('#');
        if (hexDigits.Length == 3)
        {
            hexDigits = $"{hexDigits[0]}{hexDigits[0]}{hexDigits[1]}{hexDigits[1]}{hexDigits[2]}{hexDigits[2]}";
            clean = "#" + hexDigits;
        }

        try
        {
            if (ColorConverter.ConvertFromString(clean) is Color c)
            {
                color = c;
                canonicalHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                return true;
            }
        }
        catch { }

        return false;
    }
}
