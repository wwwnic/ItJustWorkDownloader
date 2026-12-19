namespace DownloadManager.Tests.Support;

/// <summary>Timers run synchronously on Advance, outside the clock lock so scheduler callbacks can rearm them.</summary>
internal sealed class TestClock : TimeProvider
{
    readonly Lock gate = new();
    readonly HashSet<Alarm> alarms = [];
    DateTimeOffset now = DateTimeOffset.UtcNow;
    public Action<TimeSpan>? BeforeTimerChange { get; set; }

    public override DateTimeOffset GetUtcNow() { lock (gate) return now; }
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => GetUtcNow().UtcTicks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var alarm = new Alarm(this, callback, state);
        alarm.Change(dueTime, period);
        return alarm;
    }

    public void Advance(TimeSpan delta)
    {
        lock (gate) now += delta;
        while (true)
        {
            Alarm? next;
            lock (gate)
            {
                next = alarms.Where(a => a.Due <= now).MinBy(a => a.Due);
                if (next is null) return;
                next.Change(next.Period > TimeSpan.Zero ? next.Period : Timeout.InfiniteTimeSpan, next.Period);
            }
            next.Fire();
        }
    }

    sealed class Alarm(TestClock owner, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset Due;
        public TimeSpan Period;
        bool disposed;

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            owner.BeforeTimerChange?.Invoke(dueTime);
            lock (owner.gate)
            {
                if (disposed) return false;
                Period = period;
                if (dueTime == Timeout.InfiniteTimeSpan) owner.alarms.Remove(this);
                else
                {
                    Due = owner.now + dueTime;
                    owner.alarms.Add(this);
                }
                return true;
            }
        }

        public void Dispose()
        {
            lock (owner.gate)
            {
                disposed = true;
                owner.alarms.Remove(this);
            }
        }

        public ValueTask DisposeAsync() { Dispose(); return default; }
    }
}
