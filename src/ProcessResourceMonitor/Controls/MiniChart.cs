using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ProcessResourceMonitor.Controls;

public sealed record MiniSeries(string Name, IReadOnlyList<double> Values, Brush Stroke, bool Fill = false);

/// <summary>
/// 轻量多序列趋势图：固定/自适应 Y 轴、网格、时间轴、悬停竖线与提示。
/// 数据按序列传入（值已按时间窗裁剪），适合总览区多个小图。
/// </summary>
public sealed class MiniChart : FrameworkElement
{
    public static readonly DependencyProperty HoverLabelBrushProperty =
        DependencyProperty.Register(nameof(HoverLabelBrush), typeof(Brush), typeof(MiniChart),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GridBrushProperty =
        DependencyProperty.Register(nameof(GridBrush), typeof(Brush), typeof(MiniChart),
            new FrameworkPropertyMetadata(Brushes.Gainsboro, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AxisBrushProperty =
        DependencyProperty.Register(nameof(AxisBrush), typeof(Brush), typeof(MiniChart),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TipBackgroundProperty =
        DependencyProperty.Register(nameof(TipBackground), typeof(Brush), typeof(MiniChart),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush HoverLabelBrush
    {
        get => (Brush)GetValue(HoverLabelBrushProperty);
        set => SetValue(HoverLabelBrushProperty, value);
    }

    public Brush GridBrush
    {
        get => (Brush)GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public Brush AxisBrush
    {
        get => (Brush)GetValue(AxisBrushProperty);
        set => SetValue(AxisBrushProperty, value);
    }

    public Brush TipBackground
    {
        get => (Brush)GetValue(TipBackgroundProperty);
        set => SetValue(TipBackgroundProperty, value);
    }

    /// <summary>固定 Y 上限（如 100%）。为 0 时自适应。</summary>
    public double FixedMax { get; set; } = 100;

    /// <summary>Y 轴标签格式化。</summary>
    public Func<double, string> YLabelFormat { get; set; } = v => v.ToString("0") + "%";

    /// <summary>时间轴标签格式化（传入第几个点、总点数）。</summary>
    public Func<int, int, string> XLabelFormat { get; set; } = (i, n) => (i / 60).ToString();

    private IReadOnlyList<DateTime> _times = Array.Empty<DateTime>();
    private IReadOnlyList<MiniSeries> _series = Array.Empty<MiniSeries>();
    private int _hoverIndex = -1;
    private bool _hovering;

    public MiniChart()
    {
        ClipToBounds = true;
        IsHitTestVisible = true;
    }

    public void SetData(IReadOnlyList<DateTime> times, IReadOnlyList<MiniSeries> series)
    {
        _times = times;
        _series = series;
        if (_hoverIndex >= times.Count) _hoverIndex = -1;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = IndexFromX(e.GetPosition(this).X);
        if (index != _hoverIndex)
        {
            _hoverIndex = index;
            InvalidateVisual();
        }
        _hovering = index >= 0;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hovering = false;
        _hoverIndex = -1;
        InvalidateVisual();
    }

    private int IndexFromX(double x)
    {
        if (_times.Count < 2) return -1;
        var (left, right) = PlotBounds();
        if (x < left || x > right) return -1;
        var ratio = (x - left) / Math.Max(1, right - left);
        return Math.Clamp((int)Math.Round(ratio * (_times.Count - 1)), 0, _times.Count - 1);
    }

    private (double Left, double Right) PlotBounds() => (46, Math.Max(50, ActualWidth - 12));

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 40 || h < 30) return;

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var (left, right) = PlotBounds();
        const double top = 8, bottom = 18;
        var plotH = h - top - bottom;
        if (plotH < 16 || right <= left) return;

        // Y 上限
        double max = FixedMax;
        if (max <= 0)
        {
            foreach (var s in _series)
                foreach (var v in s.Values)
                    if (v > max) max = v;
            max = NiceTop(max * 1.12);
            if (max <= 0) max = 1;
        }

        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var labelBrush = AxisBrush;

        // 网格与 Y 标签
        var gridPen = new Pen(GridBrush, 1);
        gridPen.Freeze();
        for (int i = 0; i <= 4; i++)
        {
            var y = top + plotH - plotH * i / 4.0;
            dc.DrawLine(gridPen, new Point(left, y), new Point(right, y));
            var text = new FormattedText(YLabelFormat(max * i / 4), CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, typeface, 10, labelBrush, dpi);
            dc.DrawText(text, new Point(left - 6 - text.Width, y - text.Height / 2));
        }

        if (_times.Count < 2) return;

        // 时间轴标签
        var tickCount = w < 320 ? 3 : (w < 540 ? 4 : 5);
        for (int k = 0; k < tickCount; k++)
        {
            var idx = (int)Math.Round((double)k * (_times.Count - 1) / (tickCount - 1));
            var x = left + (right - left) * k / (tickCount - 1.0);
            var label = XLabelFormat(idx, _times.Count);
            var text = new FormattedText(label, CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, typeface, 10, labelBrush, dpi);
            var tx = k == 0 ? x : (k == tickCount - 1 ? x - text.Width : x - text.Width / 2);
            dc.DrawText(text, new Point(tx, top + plotH + 4));
        }

        // 序列
        var n = _times.Count;
        double X(int i) => left + (right - left) * i / (n - 1.0);
        double Y(double v) => top + plotH - plotH * Math.Clamp(v / max, 0, 1);

        foreach (var series in _series)
        {
            if (series.Values.Count != n || n < 2) continue;
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(X(0), Y(series.Values[0])), series.Fill, series.Fill);
                for (int i = 1; i < n; i++)
                    ctx.LineTo(new Point(X(i), Y(series.Values[i])), true, false);
                if (series.Fill)
                {
                    ctx.LineTo(new Point(X(n - 1), top + plotH), false, false);
                    ctx.LineTo(new Point(X(0), top + plotH), false, false);
                }
            }
            geometry.Freeze();

            if (series.Fill)
            {
                var fillBrush = series.Stroke.Clone();
                fillBrush.Opacity = 0.08;
                fillBrush.Freeze();
                dc.DrawGeometry(fillBrush, null, geometry);
            }
            var pen = new Pen(series.Stroke, 1.4) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }

        // 悬停
        if (_hovering && _hoverIndex >= 0 && _hoverIndex < n)
        {
            var hx = X(_hoverIndex);
            var hoverPen = new Pen(GridBrush, 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) };
            hoverPen.Freeze();
            dc.DrawLine(hoverPen, new Point(hx, top), new Point(hx, top + plotH));

            var rows = new List<(Brush Brush, string Text)>();
            foreach (var series in _series)
            {
                if (_hoverIndex >= series.Values.Count) continue;
                rows.Add((series.Stroke, series.Name + " " + YLabelFormat(series.Values[_hoverIndex])));
                var py = Y(series.Values[_hoverIndex]);
                dc.DrawEllipse(TipBackground, new Pen(series.Stroke, 1.4), new Point(hx, py), 3, 3);
            }

            if (rows.Count > 0)
            {
                var timeText = new FormattedText(_times[_hoverIndex].ToString("HH:mm:ss"), CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, typeface, 9.5, labelBrush, dpi);

                var lines = new List<FormattedText>();
                foreach (var (brush, text) in rows)
                {
                    var ft = new FormattedText(text, CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight, typeface, 10, brush, dpi);
                    lines.Add(ft);
                }

                var boxW = Math.Max(timeText.Width, lines.Max(l => l.Width)) + 14;
                var boxH = 6 + timeText.Height + lines.Sum(l => l.Height + 2) + 4;
                var bx = hx + 10;
                if (bx + boxW > w - 4) bx = hx - boxW - 10;
                var by = Math.Max(2, top + 2);

                var bg = TipBackground;
                var borderPen = new Pen(GridBrush, 1);
                borderPen.Freeze();
                dc.DrawRoundedRectangle(bg, borderPen, new Rect(bx, by, boxW, boxH), 4, 4);
                dc.DrawText(timeText, new Point(bx + 7, by + 3));

                var ty = by + 3 + timeText.Height;
                foreach (var line in lines)
                {
                    dc.DrawText(line, new Point(bx + 7, ty));
                    ty += line.Height + 2;
                }
            }
        }
    }

    private static double NiceTop(double v)
    {
        if (!(v > 0)) return 1;
        var exp = Math.Floor(Math.Log10(v));
        var baseVal = Math.Pow(10, exp);
        var f = v / baseVal;
        double nf = 10;
        foreach (var s in new double[] { 1, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10 })
        {
            if (f <= s + 1e-9) { nf = s; break; }
        }
        return nf * baseVal;
    }
}
