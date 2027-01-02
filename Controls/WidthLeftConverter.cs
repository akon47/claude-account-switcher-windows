using System.Globalization;
using System.Windows.Data;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>줄의 너비에서 다른 것들이 꼭 차지해야 하는 만큼(ConverterParameter)을 뺀 나머지. 크기를 정해 둔 열이 창보다 넓어져 그 옆의 것을 밀어내지 않게 한다.</summary>
public sealed class WidthLeftConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double and > 0 and var width ? Math.Max(0, width - double.Parse((string)parameter!, CultureInfo.InvariantCulture)) : double.PositiveInfinity;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
