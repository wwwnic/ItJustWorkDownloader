using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using DownloadManager.App.Engine;

namespace DownloadManager.App.Downloads;

public sealed partial class Download
{
    // Live list details only. A restart pauses the row, while the site policy survives independently.
    public string? WaitReason { get; set; }
    public DateTimeOffset? RetryAt { get; set; }
    public string? HeldSite { get; set; }
}

public sealed partial class DownloadScheduler
{
    readonly SitePolicy? policy = sites;
    sealed record Interruption(int Attempt, DateTimeOffset Due, long Completed);
    // Writes under gate. List snapshots also read these without holding the scheduler lock.
    readonly ConcurrentDictionary<long, Interruption> interruptions = new();
    volatile bool offline;
    DateTimeOffset? reconnect;
    int reconnectStarts;
    static readonly TimeSpan StartSpacing = TimeSpan.FromSeconds(2);
    CancellationTokenSource network = new();

    // Keep the token for the whole attempt. Even if connectivity comes back while the
    // workers are stopping, that interruption must not spend an automatic retry.
    CancellationTokenSource NetworkAttempt(CancellationToken ct)
    {
        lock (gate) return CancellationTokenSource.CreateLinkedTokenSource(ct, network.Token);
    }

    static string WorkUrl(Download d) =>
        d.Kind == DownloadKind.File ? d.LinkUrl ?? d.MediaUrl ?? "" : d.SourceUrl;

    void StartRecovery()
    {
        if (policy != null) policy.Changed += PolicyChanged;
        NetworkChange.NetworkAvailabilityChanged += NetworkChanged;
        offline = !NetworkInterface.GetIsNetworkAvailable();
        if (offline) network.Cancel();
    }

    void StopRecovery()
    {
        if (policy != null) policy.Changed -= PolicyChanged;
        NetworkChange.NetworkAvailabilityChanged -= NetworkChanged;
    }

    // An engine may report a hold while another thread owns the scheduler lock.
    void PolicyChanged() => ThreadPool.QueueUserWorkItem(_ =>
    {
        lock (gate)
            if (!stopping.IsCancellationRequested) StartWaiting();
    });

    void NetworkChanged(object? sender, NetworkAvailabilityEventArgs args) => SetOnline(args.IsAvailable);

    internal void SetOnline(bool online)
    {
        lock (gate)
        {
            if (stopping.IsCancellationRequested || offline == !online) return;
            offline = !online;
            if (online)
            {
                network.Dispose();
                network = new();
            }
            else network.Cancel();
            reconnect = online ? clock.GetUtcNow() : null;
            reconnectStarts = online ? settings.MaxDownloads : 0;
            StartWaiting();
        }
    }

    // Checks and transfers share the first wave of starts after connectivity returns.
    void PaceReconnect()
    {
        if (reconnect is null) return;
        if (--reconnectStarts <= 0) { reconnect = null; return; }
        reconnect = clock.GetUtcNow() + StartSpacing;
        WakeAt(reconnect.Value);
    }

    void ClearRecovery(long id) => interruptions.TryRemove(id, out _);

    // Record progress even on a site hold or network loss. The next attempt
    // may load all those pieces from disk and fail before finishing another.
    void RecordProgress(long id, TransferControl control)
    {
        var previous = interruptions.GetValueOrDefault(id);
        if (control.Completed <= (previous?.Completed ?? 0)) return;
        // Loading a saved checkpoint sets the baseline but doesn't reset retries.
        var attempt = control.Recovered ? 0 : previous?.Attempt ?? 0;
        interruptions[id] = new(attempt, previous?.Due ?? DateTimeOffset.MinValue, control.Completed);
    }

    // Called once after the engine has joined its workers, or after one preparation attempt.
    bool TryRecover(Download d, Exception error)
    {
        // The server deadline may already have elapsed while sibling workers were stopping.
        // The policy recorded the refusal at response time and gates the next trial.
        if (error is SiteHeldException || (error is EngineException { StatusCode: 429 } && policy != null))
        {
            // The shared hold takes precedence. Other downloads caught in it spend no attempts.
        }
        else if (RetryPolicy.IsTransient(error))
        {
            if (!offline)
            {
                var previous = interruptions.GetValueOrDefault(d.Id);
                var attempt = (previous?.Attempt ?? 0) + 1;
                if (RetryPolicy.Delay(attempt) is not { } delay)
                {
                    ClearRecovery(d.Id);
                    return false;
                }
                interruptions[d.Id] = new(attempt, clock.GetUtcNow() + delay, previous?.Completed ?? 0);
            }
        }
        else
        {
            ClearRecovery(d.Id);
            return false;
        }
        WaitForNetwork(d);
        return true;
    }

    static void WaitForNetwork(Download d)
    {
        d.State = DownloadState.Waiting;
        d.SpeedBytesPerSecond = null;
    }

    bool Eligible(Download d, bool dispatched = false)
    {
        if (offline) return false;
        if (policy?.GetHold(WorkUrl(d)) is { } hold)
        {
            if (!hold.Manual && hold.Until is { } until) WakeAt(until);
            return false;
        }
        var now = clock.GetUtcNow();
        if (interruptions.TryGetValue(d.Id, out var retry) && retry.Due > now)
        {
            WakeAt(retry.Due);
            return false;
        }
        if (!dispatched && reconnect is { } next && next > now)
        {
            WakeAt(next);
            return false;
        }
        return true;
    }

    void DescribeWait(Download d)
    {
        if (d.State != DownloadState.Waiting) return;
        if (policy?.GetHold(WorkUrl(d)) is { } hold)
        {
            d.WaitReason = $"{hold.Site} — {hold.Reason}";
            d.HeldSite = hold.Site;
            d.RetryAt = hold.Until;
        }
        else if (offline) d.WaitReason = "Offline";
        else if (interruptions.TryGetValue(d.Id, out var retry) && retry.Due > clock.GetUtcNow())
        {
            d.WaitReason = $"Retry {retry.Attempt} of 3";
            d.RetryAt = retry.Due;
        }
        else return;
        d.CanPlay = false;
    }
}
