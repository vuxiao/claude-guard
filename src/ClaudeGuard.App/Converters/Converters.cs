// src/ClaudeGuard.App/Converters/Converters.cs
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ClaudeGuard.Core.Audit;

namespace ClaudeGuard.App.Converters;

public static class SpeedFormatter
{
    public static string Format(long bytesPerSec) => bytesPerSec switch
    {
        < 1024 => $"{bytesPerSec} B/s",
        < 1024 * 1024 => $"{bytesPerSec / 1024.0:F1} KB/s",
        _ => $"{bytesPerSec / (1024.0 * 1024.0):F2} MB/s"
    };

    public static string FormatBytes(long b) => b switch
    {
        < 1024 => $"{b}B",
        < 1024 * 1024 => $"{b / 1024.0:F1}KB",
        _ => $"{b / (1024.0 * 1024.0):F2}MB"
    };
}

public sealed class CheckLevelToLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is CheckLevel l ? l switch
        {
            CheckLevel.Pass => "通过",
            CheckLevel.Warn => "提示",
            CheckLevel.Fail => "拦截",
            CheckLevel.Error => "异常",
            _ => "跳过"
        } : "检测中";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class CheckLevelToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush OkBrush = Frozen(0x15, 0x80, 0x3D);
    private static readonly SolidColorBrush WhiteBrush = Frozen(0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush MutedBrush = Frozen(0x6B, 0x72, 0x80);

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is CheckLevel l ? l switch
        {
            CheckLevel.Pass => OkBrush,
            CheckLevel.Warn or CheckLevel.Fail or CheckLevel.Error => WhiteBrush,
            _ => MutedBrush
        } : MutedBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class CheckLevelToBgConverter : IValueConverter
{
    private static readonly SolidColorBrush OkBg = Frozen(0xE8, 0xF8, 0xEE);
    private static readonly SolidColorBrush WarnBg = Frozen(0xF5, 0x9E, 0x0B);   // 醒目琥珀橙（实心）
    private static readonly SolidColorBrush FailBg = Frozen(0xEF, 0x44, 0x44);   // 醒目警示红（实心）
    private static readonly SolidColorBrush MutedBg = Frozen(0xE5, 0xE7, 0xEB);

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is CheckLevel l ? l switch
        {
            CheckLevel.Pass => OkBg,
            CheckLevel.Warn => WarnBg,
            CheckLevel.Fail or CheckLevel.Error => FailBg,
            _ => MutedBg
        } : MutedBg;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class CheckLevelToRowBgConverter : IValueConverter
{
    private static readonly SolidColorBrush WarnRow = Frozen(0xFF, 0xFB, 0xEB);
    private static readonly SolidColorBrush FailRow = Frozen(0xFE, 0xF2, 0xF2);

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is CheckLevel l ? l switch
        {
            CheckLevel.Warn => WarnRow,
            CheckLevel.Fail or CheckLevel.Error => FailRow,
            _ => Brushes.Transparent
        } : Brushes.Transparent;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool b = value is bool bv && bv;
        if (parameter is string s && s == "invert") b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        !string.IsNullOrWhiteSpace(value as string) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class SubscriptionFormatToLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() switch
        {
            "LocalFile" => "本地配置",
            "ClashYaml" => "Clash 订阅",
            "ClashYamlBase64" => "Clash Base64",
            "ShareUri" => "节点分享链接",
            "ShareUriBase64" => "Base64 订阅",
            _ => value?.ToString() ?? ""
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
