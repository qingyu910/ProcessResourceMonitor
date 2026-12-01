using System.ComponentModel;
using System.Windows.Media;
using ProcessResourceMonitor.Core.Models;
using ProcessResourceMonitor.Models;
using ProcessResourceMonitor.Services;

namespace ProcessResourceMonitor.ViewModels;

public sealed class ProcessRowViewModel : INotifyPropertyChanged
{
    private double _cpu;
    private long _privateWorkingSetBytes;
    private int _threads;
    private int _handles;
    private ImageSource? _icon;
    private bool _iconRequested;

    public long InstanceId { get; }
    public int Pid { get; }
    public long StartTicks { get; }
    public string Name { get; }
    public string IconText { get; }
    public string Subtitle => "PID " + Pid;
    public DateTime? StartedAt { get; }

    public string? ExecutablePath { get; private set; }

    public ImageSource? Icon => _icon;

    public ProcessSnapshot Latest { get; private set; } = null!;

    public double CpuValue => _cpu;
    public string CpuText => _cpu.ToString("0.0") + "%";
    public long PrivateWorkingSetBytes => _privateWorkingSetBytes;
    public string MemText => FormatMemory(_privateWorkingSetBytes);
    public int Threads => _threads;
    public int Handles => _handles;

    public ProcessRowViewModel(ProcessInstance instance, DateTime? startedAt)
    {
        InstanceId = instance.InstanceId;
        Pid = instance.Pid;
        StartTicks = instance.StartTicks;
        Name = instance.Name;
        StartedAt = startedAt;
        ExecutablePath = instance.ExecutablePath;
        IconText = string.IsNullOrEmpty(Name) ? "?" : Name[..1].ToUpperInvariant();
    }

    /// <summary>异步加载文件图标；已有路径则直接走缓存，否则主动探测进程路径。</summary>
    public void RequestIcon()
    {
        if (_iconRequested) return;
        _iconRequested = true;

        if (!string.IsNullOrEmpty(ExecutablePath))
        {
            var path = ExecutablePath;
            ProcessIconProvider.RequestIcon(path, this);
            return;
        }

        var pid = Pid;
        _ = Task.Run(() =>
        {
            try
            {
                var path = ProcessDetailsProvider.GetExecutablePath(pid);
                if (path is null) return;
                ProcessIconProvider.RequestIcon(path, this);
            }
            catch
            {
                // 权限不足或进程已退出：保留首字母占位
            }
        });
    }

    internal void SetIcon(ImageSource icon)
    {
        _icon = icon;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
    }

    public void Update(ProcessSnapshot snapshot)
    {
        Latest = snapshot;
        _cpu = snapshot.CpuPercent;
        _privateWorkingSetBytes = snapshot.PrivateWorkingSetBytes;
        _threads = snapshot.Threads;
        _handles = snapshot.Handles;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CpuValue)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CpuText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PrivateWorkingSetBytes)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MemText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Threads)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Handles)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private static string FormatMemory(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
            return (bytes / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";
        return (bytes / 1024 / 1024).ToString("0") + " MB";
    }
}
