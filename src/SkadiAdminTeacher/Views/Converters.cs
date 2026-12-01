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
