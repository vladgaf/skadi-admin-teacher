using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace SkadiAdminTeacher;

/// <summary>bool online → зелёная/красная точка статуса.</summary>
public class StatusBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => (SolidColorBrush)System.Windows.Application.Current.Resources[
            value is true ? "Success" : "Danger"];

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>bool outdated → красный текст, иначе приглушённый.</summary>
public class OutdatedBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => (SolidColorBrush)System.Windows.Application.Current.Resources[
            value is true ? "Danger" : "TextMuted"];

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>bool → Visible/Collapsed.</summary>
public class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Пустая строка → Visible (для плейсхолдера поля поиска).</summary>
public class EmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.IsNullOrEmpty(value as string) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Тип события → ключ геометрии иконки (StreamGeometry из ресурсов).</summary>
public class EventGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = (value as string) switch
        {
            "files_sent" => "IconSend",
            "files_received" => "IconDownload",
            "files_error" => "IconInfo",
            "blocked" => "IconLock",
            "registered" or "discovered" => "IconWifi",
            "restart" => "IconRefresh",
            "locked" => "IconLock",
            "recycle_emptied" => "IconLock",
            "restored" => "IconDownload",
            "restore_error" or "vault_skipped" => "IconInfo",
            "vault_purged" => "IconLock",
            "unlocked" => "IconUnlock",
            "profile_applied" => "IconShield",
            "custom_config" or "custom_config_reset" => "IconGear",
            _ => "IconInfo"
        };
        return System.Windows.Application.Current.Resources[key];
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Тип события → цвет иконки.</summary>
public class EventBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = (value as string) switch
        {
            "files_sent" or "files_received" or "profile_applied"
                or "custom_config" or "custom_config_reset" => "Accent",
            "locked" or "blocked" or "files_error" or "recycle_emptied"
                or "restore_error" or "vault_purged" or "vault_skipped" => "Danger",
            "unlocked" or "registered" or "discovered" or "restored" => "Success",
            _ => "TextMuted"
        };
        return (SolidColorBrush)System.Windows.Application.Current.Resources[key];
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
