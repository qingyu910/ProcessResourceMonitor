using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ProcessResourceMonitor.Controls;
using ProcessResourceMonitor.Core.Models;
using ProcessResourceMonitor.Core.Storage;
using ProcessResourceMonitor.Models;
using ProcessResourceMonitor.Services;
using ProcessResourceMonitor.ViewModels;

namespace ProcessResourceMonitor;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly HistoryStore _history;
    private readonly MainViewModel _vm = new();
    private readonly ProcessSampler _sampler = new(TimeSpan.FromSeconds(1));
    private readonly DispatcherTimer _viewDebounce;
    private readonly DispatcherTimer _statusTimer;

    private ProcessRowViewModel? _selected;
    private List<ProcessSample> _visibleSamples = new();
    private TimeSpan _span = TimeSpan.FromSeconds(60);
    private bool _followLive = true;
    private bool _paused;
    private bool _ready;
    private bool _syncingCharts;
    private bool _closing;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Drawing.Icon? _trayOwnedIcon;
    private bool _trayTipShown;
    private int _tickCount;
    private int _loadVersion;
    private int _detailsVersion;
    private DateTime _viewFrom = DateTime.Now.AddSeconds(-60);
    private DateTime _viewTo = DateTime.Now;
    private string _statusOverride = string.Empty;
    private string _userName = "—";
    private int _pendingKillPid;
    private long _pendingKillInstanceId;
    private string _pendingKillName = string.Empty;
    private ChartPoint? _cpuHoverPoint;
    private ChartPoint? _memHoverPoint;
    private bool _initialSelectionDone;

    public MainWindow(AppSettings settings, HistoryStore history)
    {
        InitializeComponent();
        _settings = settings;
        _history = history;
        DataContext = _vm;

        _viewDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _viewDebounce.Tick += async (_, _) =>
        {
            _viewDebounce.Stop();
            await LoadHistoryAsync(_viewFrom, _viewTo);
        };

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            _statusOverride = string.Empty;
            UpdateStatusUi();
        };

        CpuChart.LineBrushKey = "CpuLineBrush";
        CpuChart.ValueName = "CPU 使用率";
        CpuChart.ValueFormatter = v => v.ToString("0.0") + "%";
        CpuChart.MinTop = 2;
        CpuChart.MaxSpan = TimeSpan.FromDays(Math.Max(1, settings.RetentionDays));

        MemChart.LineBrushKey = "MemLineBrush";
        MemChart.ValueName = "私有工作集";
        MemChart.ValueFormatter = v => FormatMemoryMb(v);
        MemChart.MinTop = 100;
        MemChart.MaxSpan = TimeSpan.FromDays(Math.Max(1, settings.RetentionDays));

        CpuChart.UserViewChanged += Chart_UserViewChanged;
        MemChart.UserViewChanged += Chart_UserViewChanged;
        CpuChart.ResetToLiveRequested += (_, _) => ReturnToLive();
        MemChart.ResetToLiveRequested += (_, _) => ReturnToLive();
        CpuChart.HoverChanged += (_, e) => { _cpuHoverPoint = e.Point; UpdateChartStats(); };
        MemChart.HoverChanged += (_, e) => { _memHoverPoint = e.Point; UpdateChartStats(); };

        _sampler.SampleCompleted += OnSampleCompleted;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ProcCountText))
                UpdateEmptyState();
        };
        _ready = true;

        UpdateThemeIcon();
        UpdateSortLabels();
        UpdateStatusUi();
        UpdateEmptyState();

        Loaded += (_, _) =>
        {
            SetupTrayIcon();
            _sampler.Start();
        };
        StateChanged += Window_StateChanged;
        Closed += (_, _) => ShutdownServices();
    }

    /* ================= 采样与 UI ================= */

    private void OnSampleCompleted(SampleResult result)
    {
        try
        {
            var samples = new List<ProcessSample>(result.Snapshots.Count);
            foreach (var s in result.Snapshots)
            {
                samples.Add(new ProcessSample(
                    s.InstanceId,
                    result.Timestamp,
                    (float)s.CpuPercent,
                    (int)Math.Max(0, s.WorkingSetBytes / 1024 / 1024),
                    (int)Math.Max(0, s.PrivateWorkingSetBytes / 1024 / 1024),
                    (int)Math.Max(0, s.PrivateBytes / 1024 / 1024),
                    s.Threads,
                    s.Handles));
            }
            _history.Record(samples, result.Instances);
        }
        catch (Exception ex)
        {
            Dispatcher.BeginInvoke(() => SetTransientStatus("历史写入失败：" + ex.Message));
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ApplySampleToUi(result)));
    }

    private void ApplySampleToUi(SampleResult result)
    {
        if (_closing) return;
        _tickCount++;
        _vm.ApplySample(result);

        if (_selected is not null && _vm.Find(_selected.InstanceId) is null)
        {
            var exitedName = _selected.Name;
            ClearSelected();
            SetTransientStatus(exitedName + " 已退出");
            _initialSelectionDone = true;
            SelectFirstVisible();
            return;
        }

        if (_selected is null && !_initialSelectionDone && _tickCount >= 2)
        {
            if (_vm.SortKey != "name")
                _vm.RefreshSort();
            SelectFirstVisible();
            if (_selected is not null)
                _initialSelectionDone = true;
        }

        if (_selected is not null)
        {
            var snapshot = result.Snapshots.FirstOrDefault(s => s.InstanceId == _selected.InstanceId);
            if (snapshot is not null)
            {
                var newSample = new ProcessSample(
                    snapshot.InstanceId,
                    result.Timestamp,
                    (float)snapshot.CpuPercent,
                    (int)Math.Max(0, snapshot.WorkingSetBytes / 1024 / 1024),
                    (int)Math.Max(0, snapshot.PrivateWorkingSetBytes / 1024 / 1024),
                    (int)Math.Max(0, snapshot.PrivateBytes / 1024 / 1024),
                    snapshot.Threads,
                    snapshot.Handles);

                if (_followLive && !_paused)
                    AppendLiveSample(newSample, snapshot.SampleTime);
            }

            UpdateHero(_selected);
            UpdateCardsAndStats();
            UpdateUptime();
        }

        if (_tickCount % 3 == 0 && _selected is not null && _vm.SortKey != "name")
        {
            _vm.RefreshSort();
            if (_selected is not null && _vm.VisibleRows.Contains(_selected) && !ReferenceEquals(ProcessList.SelectedItem, _selected))
                ProcessList.SelectedItem = _selected;
        }
    }

    private void AppendLiveSample(ProcessSample sample, DateTime sampleTime)
    {
        if (_selected is null) return;
        if (_visibleSamples.Count > 0 && _visibleSamples[^1].Timestamp >= sample.Timestamp)
            return;

        _visibleSamples.Add(sample);
        _viewTo = sampleTime;
        _viewFrom = _viewTo - _span;
        var cutoff = ToUnix(_viewFrom) - 2;
        _visibleSamples.RemoveAll(s => s.Timestamp < cutoff);

        ApplyChartData(_viewFrom, _viewTo);
    }

    private void SelectFirstVisible()
    {
        if (_selected is not null) return;
        var row = _vm.VisibleRows.FirstOrDefault(r => r.Pid != Environment.ProcessId)
                  ?? _vm.VisibleRows.FirstOrDefault();
        if (row is not null)
        {
            ProcessList.SelectedItem = row;
            ProcessList.ScrollIntoView(row);
        }
        else
        {
            ClearDetails();
        }
    }

    private async Task LoadHistoryAsync(DateTime from, DateTime to)
    {
        var row = _selected;
        if (row is null) return;

        var version = ++_loadVersion;
        IReadOnlyList<ProcessSample> data;
        try
        {
            data = await Task.Run(() => _history.Query(row.InstanceId, ToUnix(from), ToUnix(to) + 1, 4000));
        }
        catch (Exception ex)
        {
            _ = Dispatcher.BeginInvoke(() => SetTransientStatus("读取历史失败：" + ex.Message));
            return;
        }

        if (_closing || version != _loadVersion || !ReferenceEquals(row, _selected)) return;

        _viewFrom = from;
        _viewTo = to;
        _visibleSamples = data.OrderBy(s => s.Timestamp).ToList();
        ApplyChartData(from, to);
        UpdateCardsAndStats();
    }

    private void ApplyChartData(DateTime from, DateTime to)
    {
        var cpuPoints = new List<ChartPoint>(_visibleSamples.Count);
        var memPoints = new List<ChartPoint>(_visibleSamples.Count);
        foreach (var sample in _visibleSamples)
        {
            var time = FromUnix(sample.Timestamp);
            cpuPoints.Add(new ChartPoint(time, sample.Cpu));
            if (sample.PrivateWorkingSetMb > 0)
                memPoints.Add(new ChartPoint(time, sample.PrivateWorkingSetMb));
        }

        _syncingCharts = true;
        CpuChart.SetData(cpuPoints, from, to);
        MemChart.SetData(memPoints, from, to);
        _syncingCharts = false;
        UpdateChartStats();
    }

    /* ================= 选择与详情 ================= */

    private void ProcessList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProcessList.SelectedItem is not ProcessRowViewModel row)
        {
            if (_selected is not null && !_vm.VisibleRows.Contains(_selected))
                ClearSelected();
            return;
        }
        if (ReferenceEquals(row, _selected))
            return;

        _selected = row;
        _initialSelectionDone = true;
        KillButton.IsEnabled = true;
        ClearChartHover();
        _followLive = true;
        ShowBrowse(false);
        _loadVersion++;
        _visibleSamples.Clear();
        _viewFrom = DateTime.Now.AddSeconds(-_span.TotalSeconds);
        _viewTo = DateTime.Now;

        UpdateHero(row);
        UpdateCardsAndStats();
        UpdateInfo();
        CpuChart.SetData(Array.Empty<ChartPoint>(), _viewFrom, _viewTo);
        MemChart.SetData(Array.Empty<ChartPoint>(), _viewFrom, _viewTo);
        ClearChartStats();
        _ = LoadHistoryAsync(_viewFrom, _viewTo);
        _ = LoadDetailsAsync(row);
    }

    private void UpdateHero(ProcessRowViewModel row)
    {
        HeroStatePanel.Visibility = Visibility.Visible;
        HeroAvatarText.Text = row.IconText;
        HeroNameText.Text = row.Name;
        HeroMetaText.Text = "PID " + row.Pid
                            + (row.StartedAt is { } start ? " · 启动于 " + start.ToString("HH:mm") : string.Empty)
                            + (_userName != "—" ? " · " + _userName : string.Empty);
        StatusPidText.Text = "PID " + row.Pid;
    }

    private async Task LoadDetailsAsync(ProcessRowViewModel row)
    {
        var version = ++_detailsVersion;
        InfoPriorityText.Text = "—";
        InfoUserText.Text = "—";
        InfoPathText.Text = "—";
        InfoPathText.ToolTip = null;

        var details = await ProcessDetailsProvider.GetAsync(row.Pid);
        if (_closing || version != _detailsVersion || !ReferenceEquals(_selected, row)) return;

        InfoPriorityText.Text = details.Priority;
        InfoUserText.Text = details.UserName ?? "—";
        InfoPathText.Text = details.ExecutablePath ?? "—";
        InfoPathText.ToolTip = details.ExecutablePath;
        if (!string.IsNullOrWhiteSpace(details.UserName))
        {
            _userName = details.UserName;
            UpdateHero(row);
        }
    }

    private void UpdateCardsAndStats()
    {
        var row = _selected;
        if (row is null) { ClearDetails(); return; }

        var current = row.Latest;
        CpuValueText.Text = row.CpuValue.ToString("0.0");

        var memBytes = current.PrivateWorkingSetBytes;
        if (memBytes >= 1024L * 1024 * 1024)
        {
            MemValueText.Text = (memBytes / 1024.0 / 1024 / 1024).ToString("0.00");
            MemUnitText.Text = "GB";
        }
        else
        {
            MemValueText.Text = Math.Round(memBytes / 1024.0 / 1024).ToString("0");
            MemUnitText.Text = "MB";
        }

        MemPrivateText.Text = FormatMemoryBytes(current.PrivateBytes);
        ThreadsValueText.Text = row.Threads.ToString();
        HandlesValueText.Text = row.Handles.ToString("N0");

        double cpuPeak = row.CpuValue, cpuAvg = row.CpuValue;
        long memPeak = current.PrivateWorkingSetBytes;
        int thMin = row.Threads, thMax = row.Threads, hdMin = row.Handles, hdMax = row.Handles;

        if (_visibleSamples.Count > 0)
        {
            cpuPeak = 0;
            cpuAvg = 0;
            memPeak = 0;
            thMin = int.MaxValue;
            hdMin = int.MaxValue;
            thMax = 0;
            hdMax = 0;
            foreach (var s in _visibleSamples)
            {
                cpuPeak = Math.Max(cpuPeak, s.Cpu);
                cpuAvg += s.Cpu;
                memPeak = Math.Max(memPeak, (long)s.PrivateWorkingSetMb * 1024 * 1024);
                thMin = Math.Min(thMin, s.Threads);
                thMax = Math.Max(thMax, s.Threads);
                hdMin = Math.Min(hdMin, s.Handles);
                hdMax = Math.Max(hdMax, s.Handles);
            }
            cpuAvg /= _visibleSamples.Count;
        }

        CpuPeakText.Text = cpuPeak.ToString("0.0") + "%";
        CpuAvgText.Text = cpuAvg.ToString("0.0") + "%";
        MemPeakText.Text = FormatMemoryBytes(memPeak);
        ThreadsRangeText.Text = thMin == thMax ? thMin.ToString() : thMin + " – " + thMax;
        HandlesRangeText.Text = hdMin == hdMax ? hdMin.ToString("N0") : hdMin.ToString("N0") + " – " + hdMax.ToString("N0");

        UpdateInfo();
        UpdateChartStats();
    }

    private void UpdateChartStats()
    {
        if (_visibleSamples.Count == 0)
        {
            ClearChartStats();
            return;
        }

        var last = _visibleSamples[^1];
        double sum = 0, peak = 0;
        foreach (var s in _visibleSamples)
        {
            sum += s.Cpu;
            peak = Math.Max(peak, s.Cpu);
        }

        CpuStatsText.Text = $"当前 {last.Cpu:0.0}% · 均值 {sum / _visibleSamples.Count:0.0}% · 峰值 {peak:0.0}%";
        MemStatsText.Text = $"当前 {FormatMemoryMb(last.PrivateWorkingSetMb)} · 提交 {FormatMemoryMb(last.PrivateMb)}";

        if (_cpuHoverPoint is { } cpuPoint)
            CpuStatsText.Text = $"{cpuPoint.Time:HH:mm:ss} · {cpuPoint.Value:0.0}%";
        if (_memHoverPoint is { } memPoint)
            MemStatsText.Text = $"{memPoint.Time:HH:mm:ss} · {FormatMemoryMb(memPoint.Value)}";
    }

    private void ClearChartHover()
    {
        _cpuHoverPoint = null;
        _memHoverPoint = null;
        CpuChart.ClearHover();
        MemChart.ClearHover();
        UpdateChartStats();
    }

    private void ClearChartStats()
    {
        CpuStatsText.Text = "—";
        MemStatsText.Text = "—";
    }

    private void UpdateInfo()
    {
        var row = _selected;
        if (row is null) return;

        if (row.StartedAt is { } started)
        {
            InfoStartText.Text = started.ToString("HH:mm");
            InfoUptimeText.Text = FormatDuration(DateTime.Now - started);
        }
        else
        {
            InfoStartText.Text = "—";
            InfoUptimeText.Text = "—";
        }
    }

    private void UpdateUptime() => UpdateInfo();

    private void ClearSelected()
    {
        _loadVersion++;
        _selected = null;
        _visibleSamples.Clear();
        ProcessList.SelectedItem = null;
        KillButton.IsEnabled = false;
        ClearChartHover();
        var now = DateTime.Now;
        var from = now - _span;
        CpuChart.SetData(Array.Empty<ChartPoint>(), from, now);
        MemChart.SetData(Array.Empty<ChartPoint>(), from, now);
        ClearChartStats();
        ClearDetails();
    }

    private void ClearDetails()
    {
        KillButton.IsEnabled = false;
        HeroStatePanel.Visibility = Visibility.Collapsed;
        HeroNameText.Text = "未选择进程";
        HeroAvatarText.Text = "?";
        HeroMetaText.Text = "从左侧列表选择一个进程";
        CpuValueText.Text = "—";
        MemValueText.Text = "—";
        MemUnitText.Text = "—";
        CpuPeakText.Text = "—";
        CpuAvgText.Text = "—";
        MemPrivateText.Text = "—";
        MemPeakText.Text = "—";
        ThreadsValueText.Text = "—";
        ThreadsRangeText.Text = "—";
        HandlesValueText.Text = "—";
        HandlesRangeText.Text = "—";
        InfoStartText.Text = "—";
        InfoUptimeText.Text = "—";
        InfoPriorityText.Text = "—";
        InfoUserText.Text = "—";
        InfoPathText.Text = "—";
        StatusPidText.Text = "PID —";
        ClearChartStats();
    }

    /* ================= 图表交互 ================= */

    private void Chart_UserViewChanged(object? sender, ChartViewChangedEventArgs e)
    {
        if (_syncingCharts || _closing) return;

        _followLive = false;
        _viewFrom = e.From;
        _viewTo = e.To;
        ShowBrowse(true);

        _syncingCharts = true;
        if (ReferenceEquals(sender, CpuChart))
            MemChart.SetViewOnly(e.From, e.To);
        else
            CpuChart.SetViewOnly(e.From, e.To);
        _syncingCharts = false;

        _viewDebounce.Stop();
        _viewDebounce.Start();
    }

    private void ReturnToLive()
    {
        _followLive = true;
        ShowBrowse(false);
        ClearChartHover();
        _span = _span <= TimeSpan.Zero ? TimeSpan.FromSeconds(60) : _span;
        _viewTo = DateTime.Now;
        _viewFrom = _viewTo - _span;
        CpuChart.SetViewOnly(_viewFrom, _viewTo);
        MemChart.SetViewOnly(_viewFrom, _viewTo);
        _ = LoadHistoryAsync(_viewFrom, _viewTo);
    }

    private void ShowBrowse(bool show)
    {
        BrowseHint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BackToLiveButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BackToLiveButton_Click(object sender, RoutedEventArgs e) => ReturnToLive();

    private void Range_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { IsChecked: true, Tag: string tag } || !int.TryParse(tag, out var seconds))
            return;

        _span = TimeSpan.FromSeconds(seconds);
        _followLive = true;
        ShowBrowse(false);
        ClearChartHover();
        var to = DateTime.Now;
        var from = to - _span;
        _viewFrom = from;
        _viewTo = to;
        CpuChart.SetViewOnly(from, to);
        MemChart.SetViewOnly(from, to);
        if (_selected is not null)
            _ = LoadHistoryAsync(from, to);
    }

    /* ================= 操作与主题 ================= */

    private void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        if (_paused)
        {
            _sampler.Stop();
            try { _history.Flush(); } catch { }
        }
        else
        {
            _sampler.Start(resetBaseline: true);
            if (_followLive)
            {
                var to = DateTime.Now;
                var from = to - _span;
                _viewFrom = from;
                _viewTo = to;
                CpuChart.SetViewOnly(from, to);
                MemChart.SetViewOnly(from, to);
                _ = LoadHistoryAsync(from, to);
            }
        }

        PauseLabelText.Text = _paused ? "继续采样" : "暂停采样";
        PauseIconText.Text = _paused ? "\uE768" : "\uE769";
        PausedHint.Visibility = _paused ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatusUi();
    }

    private void Sort_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { IsChecked: true, Tag: string key }) return;
        _vm.SetSort(key);
        UpdateSortLabels();
        if (_selected is not null && _vm.VisibleRows.Contains(_selected))
            ProcessList.SelectedItem = _selected;
    }

    private void UpdateSortLabels()
    {
        var key = _vm.SortKey;
        SortCpuRadio.Content = "CPU" + (key == "cpu" ? " ↓" : string.Empty);
        SortMemRadio.Content = "内存" + (key == "mem" ? " ↓" : string.Empty);
        SortNameRadio.Content = "名称" + (key == "name" ? " ↑" : string.Empty);
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        var next = ThemeService.Current == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
        ThemeService.Apply(next, this);
        _settings.Theme = next == AppTheme.Dark ? "dark" : "light";
        _settings.Save();
        UpdateThemeIcon();
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            CpuChart.ApplyTheme();
            MemChart.ApplyTheme();
        }));
    }

    private void UpdateThemeIcon()
    {
        ThemeIconText.Text = ThemeService.Current == AppTheme.Dark ? "\uE706" : "\uE708";
    }

    private void SearchInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchPlaceholder is not null)
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchInput.Text) ? Visibility.Visible : Visibility.Collapsed;

        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_selected is not null && !_vm.VisibleRows.Contains(_selected))
                ClearSelected();
        }));
    }

    /* ================= 结束进程 ================= */

    private void KillButton_Click(object sender, RoutedEventArgs e)
    {
        var row = _selected;
        if (row is null) return;

        _pendingKillPid = row.Pid;
        _pendingKillInstanceId = row.InstanceId;
        _pendingKillName = row.Name;
        KillMessageText.Text = $"确定要结束 {row.Name}（PID {row.Pid}）吗？未保存的数据可能会丢失。";
        KillOverlay.Visibility = Visibility.Visible;
        CancelKillButton.Focus();
    }

    private void CancelKillButton_Click(object sender, RoutedEventArgs e) => HideKillOverlay();

    private void KillOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, KillOverlay))
            HideKillOverlay();
    }

    private void HideKillOverlay()
    {
        KillOverlay.Visibility = Visibility.Collapsed;
        KillButton.Focus();
    }

    private void ConfirmKillButton_Click(object sender, RoutedEventArgs e)
    {
        HideKillOverlay();
        if (_pendingKillPid == Environment.ProcessId)
        {
            SetTransientStatus("不能结束当前程序自身");
            return;
        }

        try
        {
            using var process = Process.GetProcessById(_pendingKillPid);
            process.Kill();
            var name = _pendingKillName;
            var instanceId = _pendingKillInstanceId;
            _vm.Remove(instanceId);
            if (_selected?.InstanceId == instanceId)
            {
                ClearSelected();
                _initialSelectionDone = true;
                SelectFirstVisible();
            }
            SetTransientStatus("已结束 " + name);
        }
        catch (Exception ex)
        {
            SetTransientStatus("结束失败：" + ex.Message);
        }
    }

    /* ================= 状态与关闭 ================= */

    private void UpdateEmptyState()
    {
        if (EmptyListText is null) return;
        var hasVisible = _vm.VisibleRows.Any();
        EmptyListText.Text = string.IsNullOrWhiteSpace(_vm.SearchText) ? "正在读取进程…" : "没有匹配的进程";
        EmptyListText.Visibility = hasVisible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateStatusUi()
    {
        if (!string.IsNullOrEmpty(_statusOverride))
            StatusText.Text = _statusOverride;
        else
            StatusText.Text = _paused ? "采样已暂停" : "采样中 · 每 1.0 秒";

        SideLiveText.Text = _paused ? "采样已暂停" : "每 1 秒刷新";
    }

    private void SetTransientStatus(string text)
    {
        _statusOverride = text;
        UpdateStatusUi();
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && KillOverlay.Visibility == Visibility.Visible)
        {
            HideKillOverlay();
            e.Handled = true;
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e) => ShutdownServices();

    private void ShutdownServices()
    {
        if (_closing) return;
        _closing = true;
        _viewDebounce.Stop();
        _statusTimer.Stop();
        _sampler.Stop();
        _sampler.Dispose();
        try { _history.Flush(); } catch { }

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        _trayOwnedIcon?.Dispose();
        _trayOwnedIcon = null;
    }

    /* ================= 托盘 ================= */

    private void SetupTrayIcon()
    {
        if (_trayIcon is not null) return;

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("显示主界面", null, (_, _) => ShowFromTray());
        menu.Items.Add("收进托盘", null, (_, _) => HideToTray());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Close());

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "进程资源监视器",
            Visible = true,
            ContextMenuStrip = menu
        };

        try
        {
            _trayOwnedIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        }
        catch
        {
            _trayOwnedIcon = null;
        }
        _trayIcon.Icon = _trayOwnedIcon ?? System.Drawing.SystemIcons.Application;
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left)
                ShowFromTray();
        };
        _trayIcon.DoubleClick += (_, _) => ShowFromTray();
    }

    private void HideToTray()
    {
        if (_closing || !IsVisible) return;

        ShowInTaskbar = false;
        Hide();

        if (!_trayTipShown && _trayIcon is not null)
        {
            _trayTipShown = true;
            try
            {
                _trayIcon.ShowBalloonTip(2200, "进程资源监视器",
                    "程序已收进通知区域，单击托盘图标可恢复界面。",
                    System.Windows.Forms.ToolTipIcon.Info);
            }
            catch { }
        }
    }

    private void ShowFromTray()
    {
        if (_closing) return;

        ShowInTaskbar = true;
        if (!IsVisible) Show();
        WindowState = WindowState.Normal;
        Activate();
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                SetForegroundWindow(hwnd);
        }
        catch { }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
            Dispatcher.BeginInvoke(new Action(HideToTray));
    }

    /* ================= 工具 ================= */

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static long ToUnix(DateTime local) => new DateTimeOffset(local).ToUnixTimeSeconds();

    private static DateTime FromUnix(long ts) => DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime;

    private static string FormatMemoryBytes(long bytes)
    {
        if (bytes <= 0) return "—";
        return bytes >= 1024L * 1024 * 1024
            ? (bytes / 1024.0 / 1024 / 1024).ToString("0.00") + " GB"
            : Math.Round(bytes / 1024.0 / 1024).ToString("0") + " MB";
    }

    private static string FormatMemoryMb(double mb)
    {
        return mb >= 1024
            ? (mb / 1024).ToString("0.00") + " GB"
            : Math.Round(mb).ToString("0") + " MB";
    }

    private static string FormatDuration(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        return (int)span.TotalHours + ":" + span.Minutes.ToString("00") + ":" + span.Seconds.ToString("00");
    }
}
