using System.Globalization;

namespace ProcessAnalyzer.Models;

/// <summary>进程下的线程透视信息。</summary>
public sealed class ThreadInfo : ObservableObject
{
    public ThreadInfo(int threadId) => ThreadId = threadId;

    public int ThreadId { get; }

    private int _currentPriority;
    public int CurrentPriority
    {
        get => _currentPriority;
        set => SetProperty(ref _currentPriority, value);
    }

    private int _basePriority;
    public int BasePriority
    {
        get => _basePriority;
        set => SetProperty(ref _basePriority, value);
    }

    private string _stateText = "—";
    /// <summary>线程状态：Running / Wait / Ready / Standby / Transition / Terminated 等。</summary>
    public string StateText
    {
        get => _stateText;
        set => SetProperty(ref _stateText, value);
    }

    private string _waitReasonText = "—";
    /// <summary>等待原因：UserRequest / Executive / EventPairLow 等，仅 Wait 状态有效。</summary>
    public string WaitReasonText
    {
        get => _waitReasonText;
        set => SetProperty(ref _waitReasonText, value);
    }

    private double _cpuMilliseconds;
    public double CpuMilliseconds
    {
        get => _cpuMilliseconds;
        set
        {
            if (SetProperty(ref _cpuMilliseconds, value))
            {
                OnPropertyChanged(nameof(CpuTimeText));
            }
        }
    }

    private DateTime? _startTime;
    public DateTime? StartTime
    {
        get => _startTime;
        set
        {
            if (SetProperty(ref _startTime, value))
            {
                OnPropertyChanged(nameof(StartTimeText));
            }
        }
    }

    public string CpuTimeText => CpuMilliseconds.ToString("N0", CultureInfo.CurrentCulture) + " ms";

    public string StartTimeText => StartTime?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.CurrentCulture) ?? "—";

    public override string ToString() => $"TID {ThreadId} ({StateText})";
}
