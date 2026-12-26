using System.Globalization;
using System.Windows.Data;

namespace NETworkManager.Converters;

/// <summary>
/// Single source of truth for the active UI language. The converters are instantiated once in
/// App.xaml, so they cannot carry per-instance state; a shared flag also lets formatting helpers
/// (digit rendering) agree with the label translation.
/// </summary>
public static class Locale
{
    private static bool _persian;

    public static bool Persian
    {
        get => _persian;
        set
        {
            _persian = value;
            StatusTextConverter.Persian = value;
            ServiceTextConverter.Persian = value;
        }
    }
}

/// <summary>
/// The scanner always reports status/service names in invariant English (that is what the CSV
/// export and the DataTriggers rely on). The grid shows a localized label on top of it, so the
/// raw value stays machine readable while the Persian UI reads naturally.
/// </summary>
public sealed class StatusTextConverter : IValueConverter
{
    public static bool Persian { get; set; }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var status = value as string ?? string.Empty;
        if (!Persian) return status;
        return status switch
        {
            "Open" => "باز",
            "Closed" => "بسته",
            "Timeout" => "بی‌پاسخ",
            "Error" => "خطا",
            _ => status
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class ServiceTextConverter : IValueConverter
{
    public static bool Persian { get; set; }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var service = value as string ?? string.Empty;
        if (!Persian) return service;
        return service switch
        {
            "Unknown" => "نامشخص",
            "HTTP Proxy" => "پراکسی HTTP",
            "HTTP Alt" => "HTTP جایگزین",
            "HTTPS Alt" => "HTTPS جایگزین",
            _ => service
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}
