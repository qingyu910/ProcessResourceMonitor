using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ProcessResourceMonitor.Core.Models;
using ProcessResourceMonitor.Models;
using ProcessResourceMonitor.Services;

namespace ProcessResourceMonitor.Controls;

public sealed class GpuRowViewModel : INotifyPropertyChanged
{
    private double _util;
    private ulong _dedUsed;
    private ulong _dedLimit;
    private double _vramPercent;
    private string _detail = "—";
    private Brush _color = Brushes.Gray;

    public string Title { get; init; } = "GPU";

    public Brush Color => _color;

    public void SetColor(Brush brush)
    {
        _color = brush;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Color)));
    }

    public string UtilText => _util.ToString("0", CultureInfo.CurrentCulture) + "%";

    public GridLength VramFill => new(Math.Clamp(_vramPercent, 0.01, 1) * 100, GridUnitType.Star);
    public GridLength VramRest => new((1 - Math.Clamp(_vramPercent, 0.01, 1)) * 100, GridUnitType.Star);

    public string VramText => _dedLimit > 0
        ? (_dedUsed / 1024.0 / 1024 / 1024).ToString("0.0", CultureInfo.CurrentCulture)
          + " / " + (_dedLimit / 1024.0 / 1024 / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " GB"
        : "—";

    public string DetailText => _detail;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(GpuSnapshot snapshot)
    {
        _util = snapshot.UtilizationPercent;
        _dedUsed = snapshot.DedicatedUsedBytes;
        _dedLimit = snapshot.DedicatedLimitBytes;
        _vramPercent = _dedLimit > 0 ? (double)_dedUsed / _dedLimit : 0;

        var parts = new List<string>();
        if (snapshot.Engine3DPercent > 0.05) parts.Add("3D " + snapshot.Engine3DPercent.ToString("0") + "%");
        if (snapshot.EngineVideoDecodePercent > 0.05) parts.Add("解码 " + snapshot.EngineVideoDecodePercent.ToString("0") + "%");
        if (snapshot.EngineCopyPercent > 0.05) parts.Add("复制 " + snapshot.EngineCopyPercent.ToString("0") + "%");
        _detail = "引擎 " + (parts.Count > 0 ? string.Join(" · ", parts) : "空闲");

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UtilText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VramFill)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VramRest)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VramText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailText)));
    }
}

public partial class OverviewPanel : UserControl
{
    private readonly ObservableCollection<GpuRowViewModel> _gpuRows = new();
    private SystemHistory _history = new(1);
    private MachineInfo? _machine;
    private SystemSnapshot? _lastSnapshot;
    private IReadOnlyList<DateTime> _windowTimes = Array.Empty<DateTime>();
    private int _rangeSeconds = 60;
    private bool _paused;
    private bool _collapsed;

    public event EventHandler? CollapseToggled;
    public event EventHandler? ThemeToggleRequested;

    public OverviewPanel()
    {
        InitializeComponent();
        GpuItems.ItemsSource = _gpuRows;

        CpuChart.YLabelFormat = v => v.ToString("0", CultureInfo.CurrentCulture) + "%";
        MemChart.YLabelFormat = v => v.ToString("0.0", CultureInfo.CurrentCulture) + " GB";
        GpuChart.YLabelFormat = v => v.ToString("0", CultureInfo.CurrentCulture) + "%";
        NetChart.YLabelFormat = v => v < 10
            ? v.ToString("0.0", CultureInfo.CurrentCulture)
            : v.ToString("0", CultureInfo.CurrentCulture);
        DiskChart.YLabelFormat = v => v.ToString("0", CultureInfo.CurrentCulture) + "%";

        // 时间轴：60 秒内显示秒，更长窗口显示分
        Func<int, int, string> xfmt = (i, n) =>
        {
            if (i < 0 || i >= _windowTimes.Count) return string.Empty;
            return _rangeSeconds <= 120
                ? _windowTimes[i].ToString("HH:mm:ss")
                : _windowTimes[i].ToString("HH:mm");
        };
        CpuChart.XLabelFormat = xfmt;
        MemChart.XLabelFormat = xfmt;
        GpuChart.XLabelFormat = xfmt;
        NetChart.XLabelFormat = xfmt;
        DiskChart.XLabelFormat = xfmt;

        ThemeService.ThemeChanged += OnThemeChanged;
        Unloaded += (_, _) => ThemeService.ThemeChanged -= OnThemeChanged;
        ApplyTheme();
    }

    public bool IsCollapsed => _collapsed;

    public int RangeSeconds => _rangeSeconds;

    public void Initialize(MachineInfo machine)
    {
        _machine = machine;
        _history = new SystemHistory(machine.LogicalProcessors);

        CpuThreadsRun.Text = machine.CpuName;
        CpuBaseText.Text = "—";

        var totalGb = machine.TotalMemoryBytes / 1024.0 / 1024 / 1024;
        MemSpecRun.Text = totalGb > 0 ? totalGb.ToString("0.0", CultureInfo.CurrentCulture) + " GB" : "—";
        if (totalGb > 0)
        {
            // 内存图纵轴固定为物理内存总量
            var top = Math.Ceiling(totalGb / 4) * 4;
            MemChart.FixedMax = top;
        }

        SysLineText.Text = machine.CpuName
                           + " · " + machine.LogicalProcessors + " 逻辑处理器"
                           + (totalGb > 0 ? " · " + totalGb.ToString("0.0", CultureInfo.CurrentCulture) + " GB" : "")
                           + " · " + machine.OsName;

        GpuCountRun.Text = machine.Gpus.Count + " 个适配器";

        _gpuRows.Clear();
        for (int i = 0; i < machine.Gpus.Count; i++)
        {
            var row = new GpuRowViewModel { Title = "GPU " + machine.Gpus[i].Index + " · " + machine.Gpus[i].Name };
            row.SetColor(GpuBrush(i));
            _gpuRows.Add(row);
        }
    }

    public void ApplySample(SystemSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        _history.Append(snapshot);
        UpdateTexts(snapshot);
        UpdateCharts();

        // GPU 行
        for (int i = 0; i < _gpuRows.Count && i < snapshot.Gpus.Count; i++)
            _gpuRows[i].Update(snapshot.Gpus[i]);

        UpdateMiniSummary();
    }

    private void UpdateTexts(SystemSnapshot s)
    {
        CpuValueText.Text = s.CpuTotalPercent.ToString("0.0", CultureInfo.CurrentCulture);
        CpuSpeedText.Text = s.CpuSpeedGhz > 0
            ? s.CpuSpeedGhz.ToString("0.00", CultureInfo.CurrentCulture) + " GHz" : "—";
        CpuBaseText.Text = s.CpuBaseGhz > 0
            ? s.CpuBaseGhz.ToString("0.00", CultureInfo.CurrentCulture) + " GHz" : "—";
        CpuKernelText.Text = s.CpuKernelPercent.ToString("0.0", CultureInfo.CurrentCulture) + "%";

        var total = s.Memory.TotalBytes;
        if (total > 0)
        {
            var pct = (s.Memory.UsedBytes + s.Memory.ModifiedBytes) * 100.0 / total;
            MemValueText.Text = pct.ToString("0", CultureInfo.CurrentCulture);

            var usedGb = s.Memory.UsedBytes / 1024.0 / 1024 / 1024;
            var totalGb = total / 1024.0 / 1024 / 1024;
            MemUsedText.Text = usedGb.ToString("0.0", CultureInfo.CurrentCulture) + " GB";
            MemTotalText.Text = " / " + totalGb.ToString("0.0", CultureInfo.CurrentCulture) + " GB";

            SetMemBar(s.Memory);
        }

        NetDownText.Text = FmtNet(s.Network.DownloadBytesPerSecond, out var downUnit);
        NetDownUnit.Text = downUnit;
        NetUpText.Text = FmtNet(s.Network.UploadBytesPerSecond, out var upUnit);
        NetUpUnit.Text = upUnit;
        NetAdapterText.Text = s.Network.AdapterDescription;
        NetLinkText.Text = s.Network.LinkSpeedBitsPerSecond > 0
            ? (s.Network.LinkSpeedBitsPerSecond / 1e6).ToString("0", CultureInfo.CurrentCulture) + " Mbps" : "—";

        DiskValueText.Text = s.Disk.ActivePercent.ToString("0", CultureInfo.CurrentCulture);
        DiskIoText.Text = "读 " + SystemHistory.FormatBytesRate(s.Disk.ReadBytesPerSecond)
                          + " · 写 " + SystemHistory.FormatBytesRate(s.Disk.WriteBytesPerSecond);
        DiskDriveText.Text = s.Disk.SystemDriveName + " 已用 "
                             + s.Disk.SystemDriveUsedPercent.ToString("0", CultureInfo.CurrentCulture) + "%";

        MemCommitText.Text = s.Memory.CommitLimitBytes > 0
            ? (s.Memory.CommitBytes / 1024.0 / 1024 / 1024).ToString("0.0", CultureInfo.CurrentCulture)
              + " / " + (s.Memory.CommitLimitBytes / 1024.0 / 1024 / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " GB"
            : "—";
    }

    private void SetMemBar(MemorySnapshot mem)
    {
        var total = Math.Max(1, mem.TotalBytes);
        MemUsedCol.Width = Star(mem.UsedBytes / (double)total);
        MemModifiedCol.Width = Star(mem.ModifiedBytes / (double)total);
        MemStandbyCol.Width = Star(mem.StandbyBytes / (double)total);
        MemFreeCol.Width = Star(mem.FreeBytes / (double)total);

        MemUsedLegend.Text = FmtGb(mem.UsedBytes);
        MemModifiedLegend.Text = FmtGb(mem.ModifiedBytes);
        MemStandbyLegend.Text = FmtGb(mem.StandbyBytes);
        MemFreeLegend.Text = FmtGb(mem.FreeBytes);
    }

    private static GridLength Star(double ratio)
        => new(Math.Max(0.0001, ratio) * 100, GridUnitType.Star);

    private static string FmtGb(ulong bytes)
        => (bytes / 1024.0 / 1024 / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " GB";

    private static string FmtNet(double bytesPerSecond, out string unit)
    {
        if (bytesPerSecond >= 1024 * 1024)
        {
            unit = "MB/s";
            return (bytesPerSecond / 1024 / 1024).ToString("0.0", CultureInfo.CurrentCulture);
        }
        unit = "KB/s";
        return Math.Max(0, bytesPerSecond / 1024).ToString("0.0", CultureInfo.CurrentCulture);
    }

    private void UpdateCharts()
    {
        var times = _history.TimesWindow(_rangeSeconds);
        _windowTimes = times;

        CpuChart.SetData(times, new[]
        {
            new MiniSeries("CPU", _history.CpuWindow(_rangeSeconds), ThemeService.Brush("CpuLineBrush"), Fill: true)
        });

        MemChart.SetData(times, new[]
        {
            new MiniSeries("内存", _history.MemWindow(_rangeSeconds), ThemeService.Brush("MemLineBrush"), Fill: true)
        });

        var gpuSeries = new List<MiniSeries>();
        for (int i = 0; i < _machine!.Gpus.Count; i++)
        {
            gpuSeries.Add(new MiniSeries("GPU " + _machine.Gpus[i].Index,
                _history.GpuWindow(_machine.Gpus[i].Index, _rangeSeconds), GpuBrush(i)));
        }
        GpuChart.SetData(times, gpuSeries);

        NetChart.SetData(times, new[]
        {
            new MiniSeries("下载", _history.NetDownWindow(_rangeSeconds), ThemeService.Brush("NetDownBrush")),
            new MiniSeries("上传", _history.NetUpWindow(_rangeSeconds), ThemeService.Brush("NetUpBrush"))
        });

        DiskChart.SetData(times, new[]
        {
            new MiniSeries("磁盘", _history.DiskWindow(_rangeSeconds), ThemeService.Brush("DiskLineBrush"), Fill: true)
        });

        CoreGrid.SetCores(_history.CoreWindows(_rangeSeconds).ToArray()!, CoreColumns(_machine.LogicalProcessors));
    }

    private static int CoreColumns(int count)
        => count <= 4 ? Math.Max(1, count) : (count <= 9 ? 4 : 5);

    private static Brush GpuBrush(int index)
    {
        var key = index switch
        {
            0 => "GpuLineBrush",
            1 => "GpuLine2Brush",
            _ => "GpuLine3Brush"
        };
        return ThemeService.Brush(key);
    }

    private void UpdateMiniSummary()
    {
        if (!_collapsed) return;
        var s = _lastSnapshot;
        if (s is null) return;

        var total = s.Memory.TotalBytes;
        var memPct = total > 0 ? (s.Memory.UsedBytes + s.Memory.ModifiedBytes) * 100.0 / total : 0;
        var gpuText = s.Gpus.Count == 0
            ? string.Empty
            : string.Join(" · ", s.Gpus.Select(g => "GPU " + g.UtilizationPercent.ToString("0", CultureInfo.CurrentCulture) + "%"));
        var parts = new List<string>
        {
            "CPU " + s.CpuTotalPercent.ToString("0", CultureInfo.CurrentCulture) + "%",
            "内存 " + memPct.ToString("0", CultureInfo.CurrentCulture) + "%"
        };
        if (!string.IsNullOrEmpty(gpuText)) parts.Add(gpuText);
        parts.Add("↓ " + FmtNet(s.Network.DownloadBytesPerSecond, out _));
        parts.Add("磁盘 " + s.Disk.ActivePercent.ToString("0", CultureInfo.CurrentCulture) + "%");

        MiniSummaryText.Text = string.Join(" · ", parts);
    }

    private void Range_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not RadioButton { IsChecked: true, Tag: string tag } || !int.TryParse(tag, out var sec))
            return;
        _rangeSeconds = sec;
        UpdateCharts();
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        PausedText.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetCollapsed(bool collapsed)
    {
        _collapsed = collapsed;
        BodyGrid.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        MiniSummaryText.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        CollapseGlyph.Text = collapsed ? "\uE70D" : "\uE70E";
        if (collapsed) UpdateMiniSummary();
    }

    private void CollapseButton_Click(object sender, RoutedEventArgs e)
        => CollapseToggled?.Invoke(this, EventArgs.Empty);

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
        => ThemeToggleRequested?.Invoke(this, EventArgs.Empty);

    public void UpdateThemeIcon()
    {
        ThemeIconText.Text = ThemeService.Current == AppTheme.Dark ? "\uE706" : "\uE708";
    }

    private void ApplyTheme()
    {
        var card = ThemeService.Brush("TextTertiaryBrush");
        var grid = ThemeService.Brush("GridLineBrush");
        var tip = ThemeService.Brush("CardBackgroundBrush");

        foreach (var chart in new[] { CpuChart, MemChart, GpuChart, NetChart, DiskChart })
        {
            chart.AxisBrush = card;
            chart.GridBrush = grid;
            chart.TipBackground = tip;
        }

        CoreGrid.CellBackground = ThemeService.Brush("CellBackgroundBrush");
        CoreGrid.CellBorder = ThemeService.Brush("BorderBrush");
        CoreGrid.LabelBrush = ThemeService.Brush("TextTertiaryBrush");
        CoreGrid.AccentBrush = ThemeService.Brush("CpuLineBrush");
        CoreGrid.WarnBrush = ThemeService.Brush("WarnBrush");
        CoreGrid.DangerBrush = ThemeService.Brush("DangerBrush");

        UpdateThemeIcon();
    }

    private void OnThemeChanged()
    {
        ApplyTheme();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            // GPU 行颜色随主题变化
            for (int i = 0; i < _gpuRows.Count; i++)
                _gpuRows[i].SetColor(GpuBrush(i));
            UpdateCharts();
        }));
    }
}
