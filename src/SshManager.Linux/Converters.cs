using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using SshManager.App.Services;
using SshManager.App.ViewModels;
using Wpf.Ui.Controls;

namespace SshManager.App;

public sealed class StatusToBrushConverter : IValueConverter
{
    private static readonly IBrush Ok = Brush.Parse("#2EA043"), Fail = Brush.Parse("#E5534B"), Unknown = Brush.Parse("#808B949E"), Busy = Brush.Parse("#D29922");

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        HostStatus.Ok or ToastKind.Success => Ok,
        HostStatus.Failed or ToastKind.Error => Fail,
        HostStatus.Testing or ToastKind.Warning => Busy,
        _ => Unknown,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>True when the value is non-null / non-empty / true / non-zero. Parameter "invert" flips it.</summary>
public sealed class VisibleWhenConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool on = value switch
        {
            null => false,
            AvaloniaProperty => false,
            bool b => b,
            string s => s.Length > 0,
            int i => i != 0,
            _ => value != AvaloniaProperty.UnsetValue,
        };
        return parameter as string == "invert" ? !on : on;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class InvertBoolConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is bool b ? !b : value;
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is bool b ? !b : value;
}

/// <summary>
/// Stands in for WPF's data triggers. Parameter: "default|0:Failed=#DA3633|1:True=…": when binding number 0 is "Failed" use that value;
/// a later rule wins over an earlier one. "$Name" is a brush from App.axaml, an empty default means "not set".
/// </summary>
public sealed class RulesConverter : IMultiValueConverter
{
    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        var parts = ((string)parameter!).Split('|');
        var result = parts[0];
        foreach (var rule in parts.Skip(1))
        {
            int colon = rule.IndexOf(':'), equals = rule.IndexOf('=', colon);
            if (values[int.Parse(rule[..colon], CultureInfo.InvariantCulture)]?.ToString() == rule[(colon + 1)..equals]) result = rule[(equals + 1)..];
        }
        if (result.Length == 0) return targetType == typeof(string) ? "" : AvaloniaProperty.UnsetValue;
        if (typeof(IBrush).IsAssignableFrom(targetType))
            return result[0] != '$' ? Brush.Parse(result)
                : Application.Current!.TryGetResource(result[1..], null, out var brush) ? brush : AvaloniaProperty.UnsetValue;
        if (targetType == typeof(bool)) return result == "True";
        if (targetType == typeof(double)) return double.Parse(result, CultureInfo.InvariantCulture);
        if (targetType == typeof(FontWeight)) return Enum.Parse<FontWeight>(result);
        if (targetType == typeof(SymbolRegular)) return Enum.Parse<SymbolRegular>(result);
        return result;
    }
}
