using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace ProcessResourceMonitor.Controls;

/// <summary>
/// 逻辑处理器网格：每核一张迷你曲线（0–100%），按利用率着色（低=强调色、中=警示、高=危险）。
/// 单格过窄时自动退化为柱状填充。
/// </summary>
public sealed class CoreGridControl : FrameworkElement
{
    public static readonly DependencyProperty CellBackgroundProperty =
        DependencyProperty.Register(nameof(CellBackground), typeof(Brush), typeof(CoreGridControl),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CellBorderProperty =
        DependencyProperty.Register(nameof(CellBorder), typeof(Brush), typeof(CoreGridControl),
            new FrameworkPropertyMetadata(Brushes.Gainsboro, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LabelBrushProperty =
        DependencyProperty.Register(nameof(LabelBrush), typeof(Brush), typeof(CoreGridControl),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentBrushProperty =
        DependencyProperty.Register(nameof(AccentBrush), typeof(Brush), typeof(CoreGridControl),
            new FrameworkPropertyMetadata(Brushes.SteelBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WarnBrushProperty =
        DependencyProperty.Register(nameof(WarnBrush), typeof(Brush), typeof(CoreGridControl),
            new FrameworkPropertyMetadata(Brushes.Goldenrod, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DangerBrushProperty =
        DependencyProperty.Register(nameof(DangerBrush), typeof(Brush), typeof(CoreGridControl),
            new FrameworkPropertyMetadata(Brushes.IndianRed, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush CellBackground
    {
        get => (Brush)GetValue(CellBackgroundProperty);
        set => SetValue(CellBackgroundProperty, value);
    }

    public Brush CellBorder
    {
        get => (Brush)GetValue(CellBorderProperty);
        set => SetValue(CellBorderProperty, value);
    }

    public Brush LabelBrush
    {
        get => (Brush)GetValue(LabelBrushProperty);
        set => SetValue(LabelBrushProperty, value);
    }

    public Brush AccentBrush
    {
        get => (Brush)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public Brush WarnBrush
    {
        get => (Brush)GetValue(WarnBrushProperty);
        set => SetValue(WarnBrushProperty, value);
    }

    public Brush DangerBrush
    {
        get => (Brush)GetValue(DangerBrushProperty);
        set => SetValue(DangerBrushProperty, value);
    }

    private float[][] _cores = Array.Empty<float[]>();
    private int _columns = 5;

    public void SetCores(float[][] cores, int columns)
    {
        _cores = cores;
        _columns = Math.Max(1, columns);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 20 || h < 20 || _cores.Length == 0) return;

        var rows = (int)Math.Ceiling(_cores.Length / (double)_columns);
        const double gap = 6;
        var cellW = (w - gap * (_columns - 1)) / _columns;
        var cellH = (h - gap * (rows - 1)) / rows;
        if (cellW < 6 || cellH < 6) return;

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var borderPen = new Pen(CellBorder, 1);
        borderPen.Freeze();
        var accentPen = new Pen(AccentBrush, 1) { LineJoin = PenLineJoin.Round };

        for (int i = 0; i < _cores.Length; i++)
        {
            var col = i % _columns;
            var row = i / _columns;
            var x = col * (cellW + gap);
            var y = row * (cellH + gap);
            var rect = new Rect(x, y, cellW, cellH);
            dc.DrawRoundedRectangle(CellBackground, borderPen, rect, 4, 4);

            var values = _cores[i];
            var usage = values.Length > 0 ? values[^1] : 0;
            var brush = usage >= 85 ? DangerBrush : (usage >= 60 ? WarnBrush : AccentBrush);

            // 序号
            var label = new FormattedText(i.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, typeface, 8.5, LabelBrush, dpi);
            dc.DrawText(label, new Point(x + 4, y + 2));

            var plotRect = new Rect(x + 3, y + label.Height + 4, Math.Max(1, cellW - 6), Math.Max(1, cellH - label.Height - 8));
            if (plotRect.Height < 4 || values.Length < 2)
            {
                // 数据不足时退化为填充条
                var fillH = plotRect.Height * Math.Clamp(usage / 100, 0, 1);
                var fillBrush = brush.Clone();
                fillBrush.Opacity = 0.35;
                fillBrush.Freeze();
                dc.DrawRectangle(fillBrush, null,
                    new Rect(plotRect.X, plotRect.Y + plotRect.Height - fillH, plotRect.Width, fillH));
                continue;
            }

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                var n = values.Length;
                double PX(int k) => plotRect.X + plotRect.Width * k / (n - 1.0);
                double PY(double v) => plotRect.Y + plotRect.Height * (1 - Math.Clamp(v / 100, 0, 1));

                ctx.BeginFigure(new Point(PX(0), PY(values[0])), true, true);
                for (int k = 1; k < n; k++)
                    ctx.LineTo(new Point(PX(k), PY(values[k])), true, false);
                ctx.LineTo(new Point(PX(n - 1), plotRect.Y + plotRect.Height), false, false);
                ctx.LineTo(new Point(PX(0), plotRect.Y + plotRect.Height), false, false);
            }
            geometry.Freeze();

            var fillBrush2 = brush.Clone();
            fillBrush2.Opacity = 0.10;
            fillBrush2.Freeze();
            dc.DrawGeometry(fillBrush2, null, geometry);

            var lineGeometry = new StreamGeometry();
            using (var ctx = lineGeometry.Open())
            {
                var n = values.Length;
                double PX(int k) => plotRect.X + plotRect.Width * k / (n - 1.0);
                double PY(double v) => plotRect.Y + plotRect.Height * (1 - Math.Clamp(v / 100, 0, 1));
                ctx.BeginFigure(new Point(PX(0), PY(values[0])), false, false);
                for (int k = 1; k < n; k++)
                    ctx.LineTo(new Point(PX(k), PY(values[k])), true, false);
            }
            lineGeometry.Freeze();
            var linePen = new Pen(brush, 1) { LineJoin = PenLineJoin.Round };
            linePen.Freeze();
            dc.DrawGeometry(null, linePen, lineGeometry);

            ToolTip = $"逻辑处理器 {i} · {usage:0}%";
        }
    }
}
