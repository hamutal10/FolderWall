using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using FolderWall.Core.Models;

namespace FolderWall.App;

public sealed class RuleHealthToLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is RuleHealth health
            ? health switch
            {
                RuleHealth.Active => "Bloccato",
                RuleHealth.Missing => "Mancante",
                RuleHealth.Invalid => "Non corretta",
                RuleHealth.Error => "Errore",
                _ => "Non verificato"
            }
            : "Non verificato";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class RuleHealthToBackgroundConverter : IValueConverter
{
    private static readonly SolidColorBrush ActiveBrush = Brush("#123B2C");
    private static readonly SolidColorBrush MissingBrush = Brush("#3B1823");
    private static readonly SolidColorBrush InvalidBrush = Brush("#3B2C14");
    private static readonly SolidColorBrush UnknownBrush = Brush("#1B2B40");

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is RuleHealth health)
        {
            return health switch
            {
                RuleHealth.Active => ActiveBrush,
                RuleHealth.Missing => MissingBrush,
                RuleHealth.Invalid => InvalidBrush,
                RuleHealth.Error => MissingBrush,
                _ => UnknownBrush
            };
        }
        return UnknownBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;

    private static SolidColorBrush Brush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}

public sealed class RuleHealthToForegroundConverter : IValueConverter
{
    private static readonly SolidColorBrush ActiveBrush = Brush("#86EFAC");
    private static readonly SolidColorBrush MissingBrush = Brush("#FCA5A5");
    private static readonly SolidColorBrush InvalidBrush = Brush("#FCD34D");
    private static readonly SolidColorBrush UnknownBrush = Brush("#C7D5E5");

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is RuleHealth health)
        {
            return health switch
            {
                RuleHealth.Active => ActiveBrush,
                RuleHealth.Missing => MissingBrush,
                RuleHealth.Invalid => InvalidBrush,
                RuleHealth.Error => MissingBrush,
                _ => UnknownBrush
            };
        }
        return UnknownBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;

    private static SolidColorBrush Brush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
