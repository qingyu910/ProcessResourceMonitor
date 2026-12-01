using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using ProcessResourceMonitor.Core.Models;
using ProcessResourceMonitor.Models;
using ProcessResourceMonitor.Services;

namespace ProcessResourceMonitor.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly Dictionary<long, ProcessRowViewModel> _rows = new();
    private string _searchText = string.Empty;
    private string _sortKey = "cpu";
    private string _procCountText = "—";
    private string _totalText = "—";

    public ObservableCollection<ProcessRowViewModel> Processes { get; } = new();
    public ICollectionView ProcessView { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (_searchText == value) return;
            _searchText = value ?? string.Empty;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SearchText)));
            ProcessView.Refresh();
            UpdateCounts();
        }
    }

    public string ProcCountText
    {
        get => _procCountText;
        private set { _procCountText = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProcCountText))); }
    }

    public string TotalText
    {
        get => _totalText;
        private set { _totalText = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TotalText))); }
    }

    public string SortKey => _sortKey;

    public event PropertyChangedEventHandler? PropertyChanged;

    public MainViewModel()
    {
        ProcessView = CollectionViewSource.GetDefaultView(Processes);
        ProcessView.Filter = Filter;
        ApplySortDescriptions();
        UpdateCounts();
    }

    public void ApplySample(SampleResult result)
    {
        var seen = new HashSet<long>();
        var instanceMap = result.Instances.ToDictionary(i => i.InstanceId);

        foreach (var snapshot in result.Snapshots)
        {
            seen.Add(snapshot.InstanceId);
            if (!_rows.TryGetValue(snapshot.InstanceId, out var row))
            {
                var instance = instanceMap.TryGetValue(snapshot.InstanceId, out var meta)
                    ? meta
                    : new ProcessInstance(snapshot.InstanceId, snapshot.Pid, snapshot.StartedAt?.Ticks ?? 0, snapshot.Name, null, null);
                row = new ProcessRowViewModel(instance, snapshot.StartedAt);
                _rows[snapshot.InstanceId] = row;
                Processes.Add(row);
                row.RequestIcon();
            }
            row.Update(snapshot);
        }

        var removed = _rows.Keys.Where(id => !seen.Contains(id)).ToList();
        foreach (var id in removed)
        {
            if (_rows.Remove(id, out var row))
            {
                ProcessIconProvider.Forget(row);
                Processes.Remove(row);
            }
        }

        UpdateCounts();
    }

    public ProcessRowViewModel? Find(long instanceId)
        => _rows.TryGetValue(instanceId, out var row) ? row : null;

    public void Remove(long instanceId)
    {
        if (_rows.Remove(instanceId, out var row))
        {
            ProcessIconProvider.Forget(row);
            Processes.Remove(row);
        }
        UpdateCounts();
    }

    public void SetSort(string key)
    {
        _sortKey = key;
        ApplySortDescriptions();
        ProcessView.Refresh();
        UpdateCounts();
    }

    public void RefreshSort()
    {
        ProcessView.Refresh();
        UpdateCounts();
    }

    public IEnumerable<ProcessRowViewModel> VisibleRows => ProcessView.Cast<ProcessRowViewModel>();

    private void ApplySortDescriptions()
    {
        ProcessView.SortDescriptions.Clear();
        switch (_sortKey)
        {
            case "mem":
                ProcessView.SortDescriptions.Add(new SortDescription(nameof(ProcessRowViewModel.PrivateWorkingSetBytes), ListSortDirection.Descending));
                break;
            case "name":
                ProcessView.SortDescriptions.Add(new SortDescription(nameof(ProcessRowViewModel.Name), ListSortDirection.Ascending));
                break;
            default:
                ProcessView.SortDescriptions.Add(new SortDescription(nameof(ProcessRowViewModel.CpuValue), ListSortDirection.Descending));
                break;
        }
    }

    private bool Filter(object item)
    {
        if (item is not ProcessRowViewModel row) return false;
        if (string.IsNullOrWhiteSpace(_searchText)) return true;
        var q = _searchText.Trim();
        return row.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
               || row.Pid.ToString().Contains(q, StringComparison.Ordinal);
    }

    private void UpdateCounts()
    {
        var visible = ProcessView.Cast<object>().Count();
        ProcCountText = visible + " 个";
        TotalText = "共 " + Processes.Count + " 个进程";
    }
}
