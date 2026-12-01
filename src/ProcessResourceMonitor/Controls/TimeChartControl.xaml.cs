using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ProcessResourceMonitor.Services;

namespace ProcessResourceMonitor.Controls;

public sealed record ChartPoint(DateTime Time, double Value);

public sealed class ChartViewChangedEventArgs : EventArgs
{
    public DateTime From { get; }
    public DateTime To { get; }

    public ChartViewChangedEventArgs(DateTime from, DateTime to)
    {
        From = from;
        To = to;
    }
}

public sealed class ChartHoverEventArgs : EventArgs
{
    public ChartPoint? Point { get; }
    public ChartHoverEventArgs(ChartPoint? point) => Point = point;
}

public partial class TimeChartControl : UserControl
{
    private readonly List<ChartPoint> _points = new();
    private readonly List<ScottPlot.Plottables.Scatter> _scatters = new();
    private ScottPlot.Plottables.VerticalLine? _hoverLine;
    private bool _hoverActive;
    private DateTime _lastHoverTime = DateTime.MinValue;
    private bool _initialized;
    private DateTime _from = DateTime.Now.AddHours(-1);
    private DateTime _to = DateTime.Now;
    private bool _dragging;
    private bool _dragChanged;
    private double _dragStartX;
    private DateTime _dragFrom;
    private DateTime _dragTo;

    public string LineBrushKey { get; set; } = "CpuLineBrush";
    public string ValueName { get; set; } = "值";
    public Func<double, string> ValueFormatter { get; set; } = v => v.ToString("0.0");
    public double MinTop { get; set; } = 2;
    public TimeSpan MinSpan { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan MaxSpan { get; set; } = TimeSpan.FromDays(7);

    public event EventHandler<ChartViewChangedEventArgs>? UserViewChanged;
    public event EventHandler<ChartHoverEventArgs>? HoverChanged;
    public event EventHandler? ResetToLiveRequested;

    public TimeChartControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        SizeChanged += (_, _) => { if (_initialized) HideHover(); };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;

        var plot = PlotView.Plot;
        plot.Axes.DateTimeTicksBottom();
        plot.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic
        {
            MaxTickCount = 5,
            LabelFormatter = v => ValueFormatter(v)
        };
        plot.Grid.IsVisible = true;
        plot.Font.Set("Segoe UI");
        _hoverLine = plot.Add.VerticalLine(DateTime.Now.ToOADate(), 1f,
            ScottPlot.Color.FromHex("#808080").WithAlpha(0.65), ScottPlot.LinePattern.Dashed);
        _hoverLine.IsVisible = false;
        plot.FigureBorder.Width = 0;
        plot.DataBorder.Width = 0;
        PlotView.Focusable = false;

        ApplyTheme();
        RebuildSeries();
        ApplyLimits();
        PlotView.Refresh();
    }

    public void ApplyTheme()
    {
        if (!_initialized) return;

        var plot = PlotView.Plot;
        var card = ThemeService.Brush("CardBackgroundBrush").Color;
        var text = ThemeService.Brush("TextSecondaryBrush").Color;
        var grid = ThemeService.Brush("GridLineBrush").Color;

        plot.FigureBackground.Color = ToPlotColor(card);
        plot.DataBackground.Color = ToPlotColor(card);
        plot.Axes.Color(ToPlotColor(text));
        plot.Grid.MajorLineColor = ToPlotColor(grid);
        plot.Grid.MinorLineColor = ToPlotColor(grid).WithAlpha(0.35);
        plot.Grid.MinorLineWidth = 0;
        plot.FigureBorder.Width = 0;
        plot.DataBorder.Width = 0;
        foreach (var axis in plot.Axes.GetAxes())
            axis.FrameLineStyle.Width = 0;
        plot.Axes.Frame(false);
        plot.Font.Set("Segoe UI");

        try
        {
            plot.Axes.Bottom.TickLabelStyle.FontSize = 10;
            plot.Axes.Left.TickLabelStyle.FontSize = 10;
            plot.Axes.Bottom.TickLabelStyle.ForeColor = ToPlotColor(text);
            plot.Axes.Left.TickLabelStyle.ForeColor = ToPlotColor(text);
        }
        catch
        {
        }

        RebuildSeries();
        PlotView.Refresh();
    }

    public void SetData(IReadOnlyList<ChartPoint> points, DateTime from, DateTime to)
    {
        _points.Clear();
        _points.AddRange(points);
        _from = from;
        _to = to;

        if (!_initialized) return;
        RebuildSeries();
        ApplyLimits();
        PlotView.Refresh();
    }

    public void SetViewOnly(DateTime from, DateTime to)
    {
        _from = from;
        _to = to;
        if (!_initialized) return;
        ApplyLimits();
        PlotView.Refresh();
        HideHover();
    }

    public (DateTime From, DateTime To) GetView() => (_from, _to);

    private void RebuildSeries()
    {
        if (!_initialized) return;

        var plot = PlotView.Plot;
        foreach (var old in _scatters)
            plot.Remove(old);
        _scatters.Clear();

        if (_points.Count == 0) return;

        var color = ScottPlot.Color.FromHex(ThemeService.Hex(LineBrushKey));
        var first = _points[0].Time;
        var last = _points[^1].Time;
        var expected = Math.Max(1.0, (last - first).TotalSeconds / Math.Max(1, _points.Count - 1));
        var gapSeconds = Math.Max(3.0, expected * 4);

        var segmentStart = 0;
        for (int i = 1; i <= _points.Count; i++)
        {
            var isEnd = i == _points.Count;
            var isGap = !isEnd && (_points[i].Time - _points[i - 1].Time).TotalSeconds > gapSeconds;
            if (!isEnd && !isGap) continue;

            var count = i - segmentStart;
            var xs = new double[count];
            var ys = new double[count];
            for (int j = 0; j < count; j++)
            {
                xs[j] = _points[segmentStart + j].Time.ToOADate();
                ys[j] = _points[segmentStart + j].Value;
            }

            var scatter = plot.Add.ScatterLine(xs, ys, color);
            scatter.LineWidth = 1.5f;
            scatter.MarkerSize = count == 1 ? 2 : 0;
            scatter.FillY = count > 1;
            scatter.FillYColor = color.WithAlpha(0.06);
            _scatters.Add(scatter);

            segmentStart = i;
        }
    }

    private void ApplyLimits()
    {
        if (!_initialized) return;
        if (_to <= _from) _to = _from.AddSeconds(1);

        double visibleMax = 0;
        foreach (var p in _points)
        {
            if (p.Time >= _from && p.Time <= _to && p.Value > visibleMax)
                visibleMax = p.Value;
        }

        var yMax = Math.Max(MinTop, visibleMax * 1.12);
        if (yMax <= 0) yMax = 1;

        var span = _to - _from;
        var plot = PlotView.Plot;
        plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.DateTimeAutomatic
        {
            MaxTickCount = 8,
            LabelFormatter = t => FormatTimeLabel(t, span)
        };

        plot.Axes.SetLimits(
            _from.ToOADate(),
            _to.ToOADate(),
            0,
            yMax);
    }

    private void InputLayer_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_initialized) return;
        var pos = e.GetPosition(InputLayer);
        var rect = GetDataRect();

        if (_dragging)
        {
            if (rect.Width <= 1) return;
            var deltaX = pos.X - _dragStartX;
            if (Math.Abs(deltaX) < 0.5) return;

            var span = _dragTo - _dragFrom;
            var shift = TimeSpan.FromTicks((long)(-deltaX / rect.Width * span.Ticks));
            var from = _dragFrom + shift;
            var to = _dragTo + shift;

            var now = DateTime.Now;
            if (to > now)
            {
                from -= to - now;
                to = now;
            }

            _from = from;
            _to = to;
            _dragChanged = true;
            ApplyLimits();
            PlotView.Refresh();
            HideHover();
            UserViewChanged?.Invoke(this, new ChartViewChangedEventArgs(_from, _to));
            return;
        }

        ShowHover(pos);
    }

    private void InputLayer_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_dragging) HideHover();
    }

    private void InputLayer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_initialized) return;
        if (e.ClickCount == 2)
        {
            ResetToLiveRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }
        var pos = e.GetPosition(InputLayer);
        var rect = GetDataRect();
        if (!rect.Contains((float)pos.X, (float)pos.Y)) return;

        _dragging = true;
        _dragChanged = false;
        _dragStartX = pos.X;
        _dragFrom = _from;
        _dragTo = _to;
        InputLayer.CaptureMouse();
        InputLayer.Cursor = Cursors.SizeWE;
        HideHover();
        e.Handled = true;
    }

    private void InputLayer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        InputLayer.ReleaseMouseCapture();
        InputLayer.Cursor = Cursors.Cross;
        if (_dragChanged)
            UserViewChanged?.Invoke(this, new ChartViewChangedEventArgs(_from, _to));
        e.Handled = true;
    }

    private void InputLayer_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_initialized) return;
        var pos = e.GetPosition(InputLayer);
        var rect = GetDataRect();
        if (!rect.Contains((float)pos.X, (float)pos.Y)) return;

        var span = _to - _from;
        var factor = e.Delta > 0 ? 0.8 : 1.25;
        var newSpan = TimeSpan.FromTicks((long)Math.Clamp(span.Ticks * factor, MinSpan.Ticks, MaxSpan.Ticks));
        var fraction = Math.Clamp((pos.X - rect.Left) / rect.Width, 0, 1);
        var cursor = _from + TimeSpan.FromTicks((long)(span.Ticks * fraction));

        var from = cursor - TimeSpan.FromTicks((long)(newSpan.Ticks * fraction));
        var to = from + newSpan;

        var now = DateTime.Now;
        if (to > now)
        {
            from -= to - now;
            to = now;
        }

        _from = from;
        _to = to;
        ApplyLimits();
        PlotView.Refresh();
        HideHover();
        UserViewChanged?.Invoke(this, new ChartViewChangedEventArgs(_from, _to));
        e.Handled = true;
    }

    private void ShowHover(Point pos)
    {
        var rect = GetDataRect();
        if (rect.Width < 2 || rect.Height < 2 || !rect.Contains((float)pos.X, (float)pos.Y) || _points.Count == 0)
        {
            HideHover();
            return;
        }

        var fraction = Math.Clamp((pos.X - rect.Left) / rect.Width, 0, 1);
        var time = _from + TimeSpan.FromTicks((long)((_to - _from).Ticks * fraction));

        ChartPoint? nearest = null;
        var best = TimeSpan.MaxValue;
        foreach (var p in _points)
        {
            var d = p.Time > time ? p.Time - time : time - p.Time;
            if (d < best)
            {
                best = d;
                nearest = p;
            }
        }

        if (nearest is null) { HideHover(); return; }

        _hoverActive = true;
        if (_hoverLine is not null && (_lastHoverTime != nearest.Time || !_hoverLine.IsVisible))
        {
            _lastHoverTime = nearest.Time;
            _hoverLine.X = nearest.Time.ToOADate();
            _hoverLine.IsVisible = true;
            PlotView.Refresh();
        }
        HoverChanged?.Invoke(this, new ChartHoverEventArgs(nearest));
    }

    private void HideHover()
    {
        if (_hoverLine is not null && _hoverLine.IsVisible)
        {
            _hoverLine.IsVisible = false;
            PlotView.Refresh();
        }
        _lastHoverTime = DateTime.MinValue;
        if (_hoverActive)
        {
            _hoverActive = false;
            HoverChanged?.Invoke(this, new ChartHoverEventArgs(null));
        }
    }

    public void ClearHover() => HideHover();

    private ScottPlot.PixelRect GetDataRect()
    {
        try
        {
            var raw = PlotView.Plot.LastRender.DataRect;
            if (raw.Width > 1 && raw.Height > 1)
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                var sx = raw.Width > ActualWidth * 1.15 ? dpi.DpiScaleX : 1.0;
                var sy = raw.Height > ActualHeight * 1.15 ? dpi.DpiScaleY : 1.0;
                return new ScottPlot.PixelRect(
                    (float)(raw.Left / sx),
                    (float)(raw.Right / sx),
                    (float)(raw.Bottom / sy),
                    (float)(raw.Top / sy));
            }
        }
        catch
        {
        }

        var left = 44f;
        var right = (float)Math.Max(left + 10, ActualWidth - 8);
        var top = 6f;
        var bottom = (float)Math.Max(top + 10, ActualHeight - 20);
        return new ScottPlot.PixelRect(left, right, bottom, top);
    }

    private static ScottPlot.Color ToPlotColor(System.Windows.Media.Color color)
        => ScottPlot.Color.FromHex($"#{color.R:X2}{color.G:X2}{color.B:X2}");

    private static string FormatTimeLabel(DateTime time, TimeSpan span)
    {
        if (span.TotalHours < 0.5) return time.ToString("HH:mm:ss");
        if (span.TotalDays < 1) return time.ToString("HH:mm");
        return time.ToString("MM-dd HH:mm");
    }
}
