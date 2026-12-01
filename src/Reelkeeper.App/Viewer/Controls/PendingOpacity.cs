// The paused picture is dimmed while the frame for a new position decodes,
// so an earlier frame never passes for the one being marked. Owner: John Redcorn.
using System.Globalization;
using Avalonia.Data.Converters;

namespace Reelkeeper.App.Viewer.Controls;

public sealed class PendingOpacity : IValueConverter
{
    public static readonly PendingOpacity Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? 0.45 : 1.0;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
