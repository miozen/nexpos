using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NexPOS.Desktop.Controls;

/// <summary>
/// 纯 WPF 原生矢量图表渲染器（折线图 / 柱状图），零外部依赖、适配星云主题色板。
/// </summary>
public static class NebulaChartRenderer
{
    public static readonly Color[] Palette =
    [
        Color.FromRgb(102, 126, 234), // Nebula Blue
        Color.FromRgb(5, 150, 105),   // Emerald
        Color.FromRgb(217, 119, 6),   // Amber
        Color.FromRgb(220, 38, 38),   // Rose
        Color.FromRgb(118, 75, 162)   // Nebula Violet
    ];

    public static void RenderLineChart(
        Canvas canvas,
        IReadOnlyList<string> labels,
        IReadOnlyList<(string Name, IReadOnlyList<decimal> Values, Color Color)> series,
        string valuePrefix = "¥")
    {
        canvas.Children.Clear();
        var w = canvas.ActualWidth;
        var h = canvas.ActualHeight;
        if (w < 80 || h < 60 || labels.Count == 0 || series.Count == 0) return;

        const double padL = 52, padR = 16, padT = 14, padB = 24;
        var plotW = w - padL - padR;
        var plotH = h - padT - padB;
        var maxVal = series.SelectMany(s => s.Values).DefaultIfEmpty(0m).Max();
        if (maxVal <= 0m) maxVal = 100m;

        var gridBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        var labelBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139));

        for (var i = 0; i <= 3; i++)
        {
            var y = padT + plotH * (1.0 - i / 3.0);
            canvas.Children.Add(new Line { X1 = padL, Y1 = y, X2 = w - padR, Y2 = y, Stroke = gridBrush, StrokeThickness = 1 });
            var tb = new TextBlock { Text = $"{valuePrefix}{maxVal * i / 3m:0}", FontSize = 10, Foreground = labelBrush };
            Canvas.SetLeft(tb, 2);
            Canvas.SetTop(tb, y - 7);
            canvas.Children.Add(tb);
        }

        var count = labels.Count;
        var stepX = count > 1 ? plotW / (count - 1) : 0;
        var stride = Math.Max(1, count / 7);
        for (var i = 0; i < count; i += stride)
        {
            var x = padL + (count > 1 ? i * stepX : plotW / 2);
            var tb = new TextBlock { Text = labels[i], FontSize = 10, Foreground = labelBrush };
            Canvas.SetLeft(tb, Math.Max(padL, Math.Min(w - 36, x - 14)));
            Canvas.SetTop(tb, h - 18);
            canvas.Children.Add(tb);
        }

        foreach (var s in series)
        {
            var brush = new SolidColorBrush(s.Color);
            var poly = new Polyline { Stroke = brush, StrokeThickness = 2.2, StrokeLineJoin = PenLineJoin.Round };
            for (var i = 0; i < s.Values.Count && i < count; i++)
            {
                var v = Math.Max(0m, s.Values[i]);
                var x = padL + (count > 1 ? i * stepX : plotW / 2);
                var y = padT + plotH * (1.0 - (double)(v / maxVal));
                poly.Points.Add(new Point(x, y));

                var dot = new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Fill = brush,
                    ToolTip = $"{s.Name} ({labels[i]}): {valuePrefix}{v:N2}"
                };
                Canvas.SetLeft(dot, x - 3);
                Canvas.SetTop(dot, y - 3);
                canvas.Children.Add(dot);
            }
            canvas.Children.Add(poly);
        }
    }

    public static void RenderBarChart(
        Canvas canvas,
        IReadOnlyList<string> labels,
        IReadOnlyList<decimal> values,
        Color barColor,
        string valuePrefix = "¥",
        string valueSuffix = "")
    {
        canvas.Children.Clear();
        var w = canvas.ActualWidth;
        var h = canvas.ActualHeight;
        if (w < 80 || h < 60 || labels.Count == 0 || values.Count == 0) return;

        const double padL = 52, padR = 14, padT = 14, padB = 24;
        var plotW = w - padL - padR;
        var plotH = h - padT - padB;
        var maxVal = values.DefaultIfEmpty(0m).Max();
        if (maxVal <= 0m) maxVal = 10m;

        var gridBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        var labelBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139));
        var barBrush = new SolidColorBrush(barColor);

        for (var i = 0; i <= 3; i++)
        {
            var y = padT + plotH * (1.0 - i / 3.0);
            canvas.Children.Add(new Line { X1 = padL, Y1 = y, X2 = w - padR, Y2 = y, Stroke = gridBrush, StrokeThickness = 1 });
            var tb = new TextBlock { Text = $"{valuePrefix}{maxVal * i / 3m:0}{valueSuffix}", FontSize = 10, Foreground = labelBrush };
            Canvas.SetLeft(tb, 2);
            Canvas.SetTop(tb, y - 7);
            canvas.Children.Add(tb);
        }

        var count = Math.Min(labels.Count, values.Count);
        var slotW = plotW / count;
        var barW = Math.Max(4, Math.Min(28, slotW * 0.62));
        var stride = count <= 12 ? 1 : Math.Max(2, count / 10);

        for (var i = 0; i < count; i++)
        {
            var v = Math.Max(0m, values[i]);
            var barH = (double)(v / maxVal) * plotH;
            var x = padL + i * slotW + (slotW - barW) / 2.0;
            var y = padT + plotH - barH;

            if (barH > 0.5)
            {
                var rect = new Border
                {
                    Width = barW,
                    Height = Math.Max(2, barH),
                    Background = barBrush,
                    CornerRadius = new CornerRadius(3, 3, 0, 0),
                    ToolTip = $"{labels[i]}: {valuePrefix}{v:N2}{valueSuffix}"
                };
                Canvas.SetLeft(rect, x);
                Canvas.SetTop(rect, y);
                canvas.Children.Add(rect);
            }

            if (i % stride == 0)
            {
                var tb = new TextBlock { Text = labels[i], FontSize = 10, Foreground = labelBrush };
                Canvas.SetLeft(tb, Math.Max(padL, x - 4));
                Canvas.SetTop(tb, h - 18);
                canvas.Children.Add(tb);
            }
        }
    }
}
