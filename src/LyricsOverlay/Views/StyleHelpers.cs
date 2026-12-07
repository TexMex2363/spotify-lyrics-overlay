using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using LyricsOverlay.Models;

namespace LyricsOverlay.Views
{
    public static class StyleHelpers
    {
        public static Color ParseColor(string? hex, Color fallback)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(hex)) return fallback;
                var o = ColorConverter.ConvertFromString(hex.Trim());
                return o is Color c ? c : fallback;
            }
            catch { return fallback; }
        }

        public static SolidColorBrush Brush(string? hex, Color fallback, double opacity = 1.0)
        {
            var b = new SolidColorBrush(ParseColor(hex, fallback)) { Opacity = Math.Clamp(opacity, 0, 1) };
            b.Freeze();
            return b;
        }

        public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        public static FontWeight ParseWeight(string? name) => (name ?? "").ToLowerInvariant() switch
        {
            "thin" => FontWeights.Thin,
            "light" => FontWeights.Light,
            "medium" => FontWeights.Medium,
            "semibold" => FontWeights.SemiBold,
            "bold" => FontWeights.Bold,
            "extrabold" => FontWeights.ExtraBold,
            "black" => FontWeights.Black,
            _ => FontWeights.Normal
        };

        public static FontFamily ParseFont(string? name)
        {
            try { return new FontFamily(string.IsNullOrWhiteSpace(name) ? "Segoe UI" : name); }
            catch { return new FontFamily("Segoe UI"); }
        }

        public static TextAlignment ToTextAlignment(OverlayTextAlignment a) => a switch
        {
            OverlayTextAlignment.Left => TextAlignment.Left,
            OverlayTextAlignment.Right => TextAlignment.Right,
            _ => TextAlignment.Center
        };

        public static HorizontalAlignment ToHorizontal(OverlayTextAlignment a) => a switch
        {
            OverlayTextAlignment.Left => HorizontalAlignment.Left,
            OverlayTextAlignment.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };

        public static string ModeName(DisplayMode m) => m switch
        {
            DisplayMode.Minimal => "Minimal",
            DisplayMode.Karaoke => "Karaoke",
            _ => "Normal"
        };
    }

    /// <summary>"#RRGGBB" → SolidColorBrush (für Farbfelder im Editor).</summary>
    public sealed class HexToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => StyleHelpers.Brush(value as string, Colors.Transparent);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => value is SolidColorBrush b ? StyleHelpers.ToHex(b.Color) : "#FFFFFF";
    }

    /// <summary>0..1 → "60 %"</summary>
    public sealed class PercentConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is double d ? $"{Math.Round(d * 100)} %" : "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
