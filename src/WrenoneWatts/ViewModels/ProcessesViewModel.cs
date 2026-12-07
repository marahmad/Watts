using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.ViewModels;

public partial class ProcessDisplayItem : ObservableObject
{
    public int ProcessId { get; }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private double _estimatedWatts;

    [ObservableProperty]
    private string _wattsText;

    [ObservableProperty]
    private double _cpuPercent;

    [ObservableProperty]
    private string _cpuText;

    [ObservableProperty]
    private double _gpuPercent;

    [ObservableProperty]
    private string _gpuText;

    [ObservableProperty]
    private ulong _workingSetBytes;

    [ObservableProperty]
    private string _ramText;

    [ObservableProperty]
    private double _diskBytesPerSec;

    [ObservableProperty]
    private string _diskText;

    [ObservableProperty]
    private string _filePath;

    public ProcessDisplayItem(ProcessMetricItem item)
    {
        ProcessId = item.ProcessId;
        _name = item.Name;
        _estimatedWatts = item.EstimatedWatts;
        _wattsText = $"{item.EstimatedWatts:F2} W";
        _cpuPercent = item.CpuPercent;
        _cpuText = FormatHelper.FormatPercent(item.CpuPercent);
        _gpuPercent = item.GpuPercent;
        _gpuText = FormatHelper.FormatPercent(item.GpuPercent);
        _workingSetBytes = item.WorkingSetBytes;
        _ramText = FormatHelper.FormatBytes(item.WorkingSetBytes);
        _diskBytesPerSec = item.DiskBytesPerSec;
        _diskText = FormatHelper.FormatBytesPerSec(item.DiskBytesPerSec);
        _filePath = item.FilePath;
    }

    public void UpdateFrom(ProcessMetricItem item)
    {
        Name = item.Name;
        EstimatedWatts = item.EstimatedWatts;
        WattsText = $"{item.EstimatedWatts:F2} W";
        CpuPercent = item.CpuPercent;
        CpuText = FormatHelper.FormatPercent(item.CpuPercent);
        GpuPercent = item.GpuPercent;
        GpuText = FormatHelper.FormatPercent(item.GpuPercent);
        WorkingSetBytes = item.WorkingSetBytes;
        RamText = FormatHelper.FormatBytes(item.WorkingSetBytes);
        DiskBytesPerSec = item.DiskBytesPerSec;
        DiskText = FormatHelper.FormatBytesPerSec(item.DiskBytesPerSec);
        FilePath = item.FilePath;
    }
}

public partial class ProcessesViewModel : ObservableObject
{
    private readonly MetricAggregator _aggregator;
    private readonly IProcessService _processService;
    private readonly DispatcherQueue? _dispatcherQueue;

    private List<ProcessMetricItem> _rawProcesses = new();
    private int? _selectedPid;

    public IReadOnlyList<string> SortModes { get; } = new[]
    {
        "Power Draw (W)",
        "CPU Usage (%)",
        "GPU Usage (%)",
        "Memory (RAM)",
        "Disk I/O"
    };

    [ObservableProperty]
    private string _selectedSortMode = "Power Draw (W)";

    [ObservableProperty]
    private int _totalProcesses;

    [ObservableProperty]
    private int _totalThreads;

    [ObservableProperty]
    private int _totalHandles;

    [ObservableProperty]
    private string _searchFilter = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isStatusError;

    [ObservableProperty]
    private ProcessDisplayItem? _selectedProcess;

    [ObservableProperty]
    private bool _hasSelectedProcess;

    public ObservableCollection<ProcessDisplayItem> ProcessItems { get; } = new();

    partial void OnSelectedProcessChanged(ProcessDisplayItem? value)
    {
        if (value != null)
        {
            _selectedPid = value.ProcessId;
        }
        HasSelectedProcess = value != null;
    }

    partial void OnSelectedSortModeChanged(string value)
    {
        ApplyFilterAndSort();
    }

    partial void OnSearchFilterChanged(string value)
    {
        ApplyFilterAndSort();
    }

    public ProcessesViewModel(MetricAggregator aggregator, IProcessService processService)
    {
        _aggregator = aggregator;
        _processService = processService;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        var latest = _aggregator.LatestSnapshot;
        if (latest.Processes.AllProcesses.Count > 0 || latest.Processes.TotalProcessCount > 0)
        {
            ApplySnapshot(latest);
        }

        _aggregator.SnapshotAvailable += OnSnapshotAvailable;
    }

    private void EnqueueOnUi(Action action)
    {
        if (_dispatcherQueue != null)
        {
            _dispatcherQueue.TryEnqueue(() => action());
        }
        else
        {
            action();
        }
    }

    private void OnSnapshotAvailable(object? sender, SystemSnapshot snapshot)
    {
        EnqueueOnUi(() => ApplySnapshot(snapshot));
    }

    private void ApplySnapshot(SystemSnapshot snapshot)
    {
        var proc = snapshot.Processes;
        TotalProcesses = proc.TotalProcessCount;
        TotalThreads = proc.TotalThreadCount;
        TotalHandles = proc.TotalHandleCount;
        _rawProcesses = proc.AllProcesses.ToList();

        ApplyFilterAndSort();
    }

    private void ApplyFilterAndSort()
    {
        IEnumerable<ProcessMetricItem> query = _rawProcesses;

        if (!string.IsNullOrWhiteSpace(SearchFilter))
        {
            query = query.Where(p =>
                p.Name.Contains(SearchFilter, StringComparison.OrdinalIgnoreCase) ||
                p.ProcessId.ToString().Contains(SearchFilter));
        }

        query = SelectedSortMode switch
        {
            "CPU Usage (%)" => query.OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.WorkingSetBytes),
            "GPU Usage (%)" => query.OrderByDescending(p => p.GpuPercent).ThenByDescending(p => p.EstimatedWatts),
            "Memory (RAM)"  => query.OrderByDescending(p => p.WorkingSetBytes).ThenByDescending(p => p.CpuPercent),
            "Disk I/O"      => query.OrderByDescending(p => p.DiskBytesPerSec).ThenByDescending(p => p.CpuPercent),
            _               => query.OrderByDescending(p => p.EstimatedWatts).ThenByDescending(p => p.CpuPercent)
        };

        var top = query.Take(100).ToList();
        int? targetPid = SelectedProcess?.ProcessId ?? _selectedPid;

        // Update existing ObservableCollection items in-place or reorder minimally so selection & scroll stay rock-solid
        var existingByPid = ProcessItems.ToDictionary(x => x.ProcessId);
        ProcessDisplayItem? restoredSelection = null;

        for (int i = 0; i < top.Count; i++)
        {
            var src = top[i];
            if (existingByPid.TryGetValue(src.ProcessId, out var existing))
            {
                existing.UpdateFrom(src);
                int currentIdx = ProcessItems.IndexOf(existing);
                if (currentIdx != i && currentIdx >= 0)
                {
                    ProcessItems.Move(currentIdx, i);
                }
                if (targetPid.HasValue && src.ProcessId == targetPid.Value)
                {
                    restoredSelection = existing;
                }
            }
            else
            {
                var created = new ProcessDisplayItem(src);
                if (i <= ProcessItems.Count)
                    ProcessItems.Insert(i, created);
                else
                    ProcessItems.Add(created);

                if (targetPid.HasValue && src.ProcessId == targetPid.Value)
                {
                    restoredSelection = created;
                }
            }
        }

        while (ProcessItems.Count > top.Count)
        {
            ProcessItems.RemoveAt(ProcessItems.Count - 1);
        }

        if (restoredSelection != null)
        {
            if (!ReferenceEquals(SelectedProcess, restoredSelection))
            {
                SelectedProcess = restoredSelection;
            }
        }
        else if (SelectedProcess != null)
        {
            SelectedProcess = null;
        }
    }

    [RelayCommand]
    private void EndTask(ProcessDisplayItem? item)
    {
        var target = item ?? SelectedProcess;
        if (target == null) return;

        int pid = target.ProcessId;
        string name = target.Name;
        bool success = _processService.KillProcess(pid, out string error);
        if (success)
        {
            _selectedPid = null;
            SelectedProcess = null;
            ProcessItems.Remove(target);
            IsStatusError = false;
            StatusMessage = $"Terminated {name} (PID {pid}).";
        }
        else
        {
            IsStatusError = true;
            StatusMessage = $"Failed to end task: {error}";
        }
    }
}
