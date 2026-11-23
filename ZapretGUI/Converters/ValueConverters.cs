using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;
using ZapretGUI.ViewModels;

namespace ZapretGUI.Converters;

/// <summary>
/// Красит пинг по порогам:
/// &lt; 100 мс — зеленый (Brush.Success)
/// 100..300 мс — желтый (Brush.Warning)
/// &gt; 300 мс — красный (Brush.Danger)
/// &lt;= 0 — нейтральный серый (Brush.Muted)
/// </summary>
public class LatencyToBrushConverter : IValueConverter
{
    public const int LowThresholdMs = 100;
    public const int HighThresholdMs = 300;

    private static readonly SolidColorBrush SuccessBrush = new(MediaColor.FromRgb(0x2F, 0x9E, 0x62)); // #2F9E62
    private static readonly SolidColorBrush WarningBrush = new(MediaColor.FromRgb(0xD9, 0x82, 0x2B)); // #D9822B
    private static readonly SolidColorBrush DangerBrush = new(MediaColor.FromRgb(0xD6, 0x4A, 0x40));  // #D64A40
    private static readonly SolidColorBrush MutedBrush = new(MediaColor.FromRgb(0x9B, 0x98, 0x93));   // #9B9893

    static LatencyToBrushConverter()
    {
        SuccessBrush.Freeze();
        WarningBrush.Freeze();
        DangerBrush.Freeze();
        MutedBrush.Freeze();
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        int ms = -1;
        if (value is int i) ms = i;
        else if (value is double d) ms = (int)d;
        else if (value is string s)
        {
            s = s.Replace("ms", "").Replace("мс", "").Trim();
            _ = int.TryParse(s, out ms);
        }

        if (ms <= 0) return MutedBrush;
        if (ms < LowThresholdMs) return SuccessBrush;
        if (ms <= HighThresholdMs) return WarningBrush;
        return DangerBrush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw freshNotSupported();

    private static NotSupportedException freshNotSupported() => new();
}

/// <summary>
/// Отображение пинга: если 0 или меньше — показывает "—", иначе "N ms"
/// </summary>
public class LatencyToTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        int ms = -1;
        if (value is int i) ms = i;
        else if (value is double d) ms = (int)d;

        if (ms <= 0) return "—";
        return $"{ms} ms";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Инвертирует булево значение
/// </summary>
public class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : false;
}

/// <summary>
/// Инвертирует булево значение в Visibility
/// </summary>
public class InverseBoolToVisConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b && b ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility v && v != Visibility.Visible;
}

/// <summary>
/// Цвет (hex-строка, Color или SolidColorBrush) с заданной прозрачностью.
/// ConverterParameter — альфа 0..1 (например 0.35). Используется для свечения и волны.
/// </summary>
public class ColorWithAlphaConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        MediaColor c = MediaColor.FromRgb(0x2F, 0x7B, 0xD6);
        try
        {
            if (value is MediaColor mc) c = mc;
            else if (value is SolidColorBrush b) c = b.Color;
            else if (value is string s && !string.IsNullOrWhiteSpace(s))
                c = (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(s);
        }
        catch { }

        double a = 1.0;
        if (parameter != null)
            double.TryParse(parameter.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out a);
        a = Math.Clamp(a, 0, 1);
        return MediaColor.FromArgb((byte)Math.Round(a * 255), c.R, c.G, c.B);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

