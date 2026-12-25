using System.Globalization;
using System.Windows;
using System.Windows.Data;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Converters;

/// <summary>true → Visible. Pass ConverterParameter="Invert" for the opposite.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is true;
        if (parameter is "Invert") flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>null or empty string → Collapsed. Pass ConverterParameter="Invert" for the opposite.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value == null || value is string { Length: 0 }) == (parameter is "Invert") ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>The toolbar icon of a view.</summary>
public sealed class ViewIconConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ViewMode mode ? Application.Current.TryFindResource(ViewModes.Info(mode).IconKey) : null;

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
