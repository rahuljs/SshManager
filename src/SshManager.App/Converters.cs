using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using SshManager.App.Services;
using SshManager.App.ViewModels;

namespace SshManager.App;

public sealed class StatusToBrushConverter : IValueConverter
{
    private static readonly Brush Ok = Freeze(new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43)));
    private static readonly Brush Fail = Freeze(new SolidColorBrush(Color.FromRgb(0xE5, 0x53, 0x4B)));
    private static readonly Brush Unknown = Freeze(new SolidColorBrush(Color.FromArgb(0x80, 0x8B, 0x94, 0x9E)));
    private static readonly Brush Busy = Freeze(new SolidColorBrush(Color.FromRgb(0xD2, 0x99, 0x22)));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        HostStatus.Ok => Ok,
        HostStatus.Failed => Fail,
        HostStatus.Testing => Busy,
        ToastKind.Success => Ok,
        ToastKind.Error => Fail,
        ToastKind.Warning => Busy,
        _ => Unknown,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }
}

/// <summary>Visible when the value is non-null / non-empty / true / non-zero. Parameter "invert" flips it.</summary>
public sealed class VisibleWhenConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool on = value switch
        {
            null => false,
            bool b => b,
            string s => s.Length > 0,
            int i => i != 0,
            _ => true,
        };
        if (parameter as string == "invert") on = !on;
        return on ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class InvertBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is bool b ? !b : value;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is bool b ? !b : value;
}
