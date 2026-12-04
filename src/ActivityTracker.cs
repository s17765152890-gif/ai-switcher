namespace AISwitcher;

internal sealed class ActivityTracker
{
    private long _window;
    private uint _process;
    private ActivityState _confirmed;
    private ActivityState? _unread;
    public ActivityState State { get; private set; }
    public DateTime? WorkingSince { get; private set; }
    public string Detail { get; private set; } = "";

    public bool Update(ActivityReading reading, bool foreground)
    {
        if (_window != reading.WindowHandle || _process != reading.ProcessId || reading.State == ActivityState.Offline)
        {
            _window = reading.WindowHandle;
            _process = reading.ProcessId;
            _confirmed = ActivityState.Offline;
            WorkingSince = null;
            _unread = null;
        }

        bool notify = false;
        if (reading.State != ActivityState.Unknown && reading.State != _confirmed)
        {
            if (reading.State == ActivityState.Working)
                WorkingSince = reading.ObservedAtUtc;
            else
                WorkingSince = null;
            if (reading.State == ActivityState.Failed)
            {
                notify = _unread != ActivityState.Failed;
                _unread = ActivityState.Failed;
            }
            else if (reading.State == ActivityState.Working || _unread != ActivityState.Failed)
            {
                _unread = reading.State == ActivityState.Idle && _confirmed == ActivityState.Working && !foreground
                    ? ActivityState.CompletedUnread : null;
                notify = _unread == ActivityState.CompletedUnread;
            }
            notify |= reading.State == ActivityState.Waiting;
            _confirmed = reading.State;
        }

        if (foreground && _unread == ActivityState.CompletedUnread) _unread = null;
        State = reading.State == ActivityState.Waiting ? ActivityState.Waiting
            : _unread ?? (reading.State == ActivityState.Failed ? ActivityState.Idle : reading.State);
        Detail = State switch
        {
            ActivityState.Failed when reading.State != ActivityState.Failed => "有未读的任务失败，切换到此窗口即可清除",
            ActivityState.CompletedUnread => "后台任务已完成，切换到此窗口即可清除",
            ActivityState.Idle when reading.State == ActivityState.Failed => "任务失败已查看",
            _ => reading.Detail
        };
        return notify;
    }

    public void Visit()
    {
        if (_unread is not ActivityState unread) return;
        _unread = null;
        if (State != unread) return;
        State = ActivityState.Idle;
        Detail = unread == ActivityState.Failed ? "任务失败已查看" : "后台完成已查看";
    }

    public string Caption(DateTime now) => State switch
    {
        ActivityState.Working when WorkingSince is DateTime start => "工作中 " + FormatElapsed(now - start),
        ActivityState.Waiting => "待确认",
        ActivityState.Failed => "失败",
        ActivityState.CompletedUnread => "已完成",
        _ => ""
    };

    public static string FormatElapsed(TimeSpan elapsed)
    {
        var seconds = Math.Max(0, (long)elapsed.TotalSeconds);
        return seconds < 60 ? $"0:{seconds:00}" : $"{seconds / 60}m{seconds % 60:00}s";
    }

    public static int NextPending(IReadOnlyList<ActivityState> states, int current)
    {
        foreach (var priority in PendingActivity.Priority)
            for (int offset = 1; offset <= states.Count; offset++)
            {
                int index = (current + offset) % states.Count;
                if (states[index] == priority) return index;
            }
        return -1;
    }
}

internal readonly record struct PendingActivity(int Waiting = 0, int Failed = 0, int Completed = 0)
{
    public static ReadOnlySpan<ActivityState> Priority =>
        [ActivityState.Waiting, ActivityState.Failed, ActivityState.CompletedUnread];

    public int Count => Waiting + Failed + Completed;
    public string Summary => $"待确认 {Waiting} / 失败 {Failed} / 已完成 {Completed}";

    public ActivityState Highest
    {
        get
        {
            foreach (var state in Priority)
            {
                int count = state switch
                {
                    ActivityState.Waiting => Waiting,
                    ActivityState.Failed => Failed,
                    _ => Completed
                };
                if (count > 0) return state;
            }
            return ActivityState.Idle;
        }
    }
}
