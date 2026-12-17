using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DownloadManager.App.Engine;

public sealed record SiteHold(string Site, string Reason, DateTimeOffset? Until, bool Manual);
public sealed class SiteHeldException() : EngineException("The site is paused. Check the Download List for details.");

/// <summary>
/// One gate shared by probes, HTTP workers and external tools. A restriction belongs to the responding
/// host and also covers the original site of requests it refused. Only hostnames are stored on disk.
/// </summary>
public sealed class SitePolicy
{
    // Accept explicit stop instructions only. Generic access errors apply to the item.
    internal static bool IsStopInstruction(string? message) => message != null &&
        System.Text.RegularExpressions.Regex.IsMatch(message,
            @"\b(?:stop (?:making|sending) requests|do not (?:send|make) (?:any )?(?:more|further) requests)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    sealed record Restriction(SiteHold Hold, HashSet<string> Origins)
    {
        [JsonIgnore] public Permit? Trial { get; set; }
        public bool AppliesTo(string site) => Hold.Site == site || Origins.Contains(site);
    }

    readonly Lock gate = new();
    readonly TimeProvider clock;
    internal TimeProvider Clock => clock;
    readonly string? path;
    readonly Dictionary<string, Restriction> restrictions = [];
    readonly HashSet<Permit> active = [];
    readonly Pulse trialChanged = new();
    // Gate the site while a stopped tool's remaining output is drained. Its next line
    // may supply a Retry-After, so don't commit to a manual hold prematurely.
    readonly Dictionary<Permit, Restriction> pending = [];
    readonly AsyncLocal<string?> origin = new();

    public event Action? Changed;

    public SitePolicy(TimeProvider clock, string? path = null)
    {
        this.clock = clock;
        this.path = path;
        if (File.Exists(path))
            foreach (var rule in JsonSerializer.Deserialize<Restriction[]>(File.ReadAllText(path)) ?? [])
                restrictions.Add(rule.Hold.Site, rule);
    }

    void Save()
    {
        if (path is null) return;
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(restrictions.Values));
        File.Move(tmp, path, overwrite: true);
    }

    static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        ? uri.IdnHost.TrimEnd('.').ToLowerInvariant() : "";

    // A resolved stream may switch hosts many times (manifest, Tracks, keys, Fragments).
    public IDisposable Origin(string url)
    {
        var previous = origin.Value;
        origin.Value = Host(url);
        return new Scope(() => origin.Value = previous);
    }

    sealed class Scope(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    SiteHold? Blocked(Restriction rule)
    {
        if (rule.Hold.Manual || rule.Hold.Until > clock.GetUtcNow()) return rule.Hold;
        return rule.Trial is null ? null : new SiteHold(rule.Hold.Site, "Checking whether the site is available", null, false);
    }

    public SiteHold? GetHold(string url)
    {
        var host = Host(url);
        lock (gate)
            return restrictions.Values.Where(rule => rule.AppliesTo(host)).Select(Blocked).FirstOrDefault(h => h != null)
                ?? pending.Values.FirstOrDefault(rule => rule.AppliesTo(host))?.Hold;
    }

    public SiteHold[] Holds()
    {
        lock (gate) return restrictions.Values.Select(Blocked).OfType<SiteHold>().ToArray();
    }

    public bool Resume(string? site)
    {
        lock (gate)
        {
            if (site is null || !restrictions.TryGetValue(site, out var rule) || !rule.Hold.Manual) return false;
            // A manual release never shortens a Retry-After supplied by another response.
            restrictions[site] = rule with { Hold = rule.Hold with { Manual = false } };
            Save();
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Reserve permission immediately before dispatch. After a hold only one trial can enter.</summary>
    public Permit Begin(string url, CancellationToken ct, string? initialUrl = null) =>
        TryBegin(url, ct, initialUrl, false, out _)!;

    // A sibling track must not abort the one request testing a released site.
    // Recheck every restriction after waking, including a renewed refusal.
    internal async ValueTask<Permit> BeginHttpAsync(string url, CancellationToken ct, string initialUrl)
    {
        while (true)
        {
            var permit = TryBegin(url, ct, initialUrl, true, out var wait);
            if (permit != null) return permit;
            await wait!.WaitAsync(ct);
        }
    }

    Permit? TryBegin(string url, CancellationToken ct, string? initialUrl, bool waitForTrial, out Task? wait)
    {
        wait = null;
        ct.ThrowIfCancellationRequested();
        var target = Host(url);
        var source = origin.Value ?? (initialUrl is null ? target : Host(initialUrl));
        bool added;
        lock (gate)
        {
            foreach (var rule in pending.Values)
            {
                if (!rule.AppliesTo(target) && !rule.AppliesTo(source)) continue;
                if (rule.AppliesTo(target)) rule.Origins.Add(source);
                throw new SiteHeldException();
            }
            var matches = restrictions.Values.Where(r => r.AppliesTo(target) || r.AppliesTo(source)).ToArray();
            var blocked = matches.FirstOrDefault(r => r.Hold.Manual || r.Hold.Until > clock.GetUtcNow());
            if (blocked == null)
            {
                blocked = matches.FirstOrDefault(r => r.Trial != null);
                if (blocked != null && waitForTrial)
                {
                    wait = trialChanged.Next;
                    return null;
                }
            }
            if (blocked is null)
            {
                var permit = new Permit(this, source, target, ct);
                active.Add(permit);
                foreach (var rule in matches) rule.Trial = permit;
                return permit;
            }

            // A new redirect to an already paused host should wait with the other affected Downloads.
            added = blocked.AppliesTo(target) && blocked.Origins.Add(source);
            if (added) Save();
        }
        if (added) Changed?.Invoke();
        throw new SiteHeldException();
    }

    void SuspendToolSite(Permit permit)
    {
        Permit[] cancel;
        lock (gate)
        {
            var rule = new Restriction(new SiteHold(permit.Target, "The tool reported a site restriction", null, false),
                [permit.Source]);
            pending.Add(permit, rule);
            foreach (var other in active)
                if (other.Target == permit.Target) rule.Origins.Add(other.Source);
            cancel = active.Where(p => p != permit && (rule.AppliesTo(p.Source) || rule.AppliesTo(p.Target))).ToArray();
        }
        foreach (var other in cancel) other.Stop();
    }

    public sealed class Permit : IDisposable
    {
        readonly SitePolicy owner;
        readonly CancellationTokenSource cancel;
        internal string Source { get; }
        internal string Target { get; }
        internal Permit(SitePolicy owner, string source, string target, CancellationToken ct)
        {
            this.owner = owner;
            Source = source;
            Target = target;
            cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        }
        public CancellationToken Token => cancel.Token;

        internal void Stop()
        {
            try { cancel.Cancel(); }
            catch (ObjectDisposedException) { /* finished while the refusal was being processed */ }
        }

        /// <summary>Call on a response, including a refusal. Dispose without reporting on a transport failure.</summary>
        public void Report(int status, string? retryAfter = null, bool stop = false) =>
            owner.Finish(this, status, retryAfter, stop);

        internal void SuspendToolSite() => owner.SuspendToolSite(this);

        internal void ReportRestriction(ToolDiagnostics diagnostics) =>
            owner.Finish(this, diagnostics.RateLimited ? 429 : diagnostics.StatusCode, null, diagnostics.Stop,
                tool: diagnostics);

        // Successful headers settle a trial immediately, but the transfer can still be suspended.
        internal void ReportHeaders(int status, string? retryAfter, bool stop) =>
            owner.Finish(this, status, retryAfter, stop, streaming: true);

        public void Dispose()
        {
            owner.Finish(this, null, null, false);
            cancel.Dispose();
        }
    }

    internal static DateTimeOffset? Deadline(TimeProvider clock, string? retryAfter)
    {
        if (!RetryConditionHeaderValue.TryParse(retryAfter, out var parsed)) return null;
        var now = clock.GetUtcNow();
        var until = parsed.Date ?? now.Add(parsed.Delta!.Value);
        return until > now ? until : null;
    }

    void Finish(Permit permit, int? status, string? retryAfter, bool stop, bool streaming = false,
        ToolDiagnostics? tool = null)
    {
        bool changed = false, save = false;
        Permit[] cancel = [];
        lock (gate)
        {
            if (!active.Contains(permit)) return;
            pending.Remove(permit, out var draining);
            if (!streaming || status is not (>= 200 and < 300) || stop) active.Remove(permit);
            var until = tool?.Until ?? (status >= 300 ? Deadline(clock, retryAfter) : null);
            var manual = stop || (tool?.Undated429 ?? (status == 429 && until is null));
            var refused = manual || until != null;
            foreach (var rule in restrictions.Values.Where(r => r.Trial == permit).ToArray())
            {
                rule.Trial = null;
                changed = true;
                // The original page may redirect or resolve again before we reach the server that
                // refused us. Its success must not release the single trial on a different host.
                if (status.HasValue && !refused)
                {
                    if (permit.Target == rule.Hold.Site) save |= restrictions.Remove(rule.Hold.Site);
                    else save |= rule.Origins.Remove(permit.Source);
                }
            }
            if (refused)
            {
                var site = permit.Target;
                restrictions.TryGetValue(site, out var prior);
                if (prior?.Hold.Until is { } previous && (until is null || previous > until)) until = previous;
                manual |= prior?.Hold.Manual == true;
                var reason = stop ? "The site asked the App to stop" : $"The server answered HTTP {status}";
                var rule = new Restriction(new SiteHold(site, reason, until, manual), prior?.Origins ?? []);
                rule.Origins.Add(permit.Source);
                if (draining != null) rule.Origins.UnionWith(draining.Origins);
                restrictions[site] = rule;
                foreach (var other in active)
                    if (other.Target == site) rule.Origins.Add(other.Source);
                cancel = active.Where(p => rule.AppliesTo(p.Source) || rule.AppliesTo(p.Target)).ToArray();
                changed = save = true;
            }
            if (changed) trialChanged.Signal();
            if (save) Save();
        }
        // Cancellation callbacks and scheduler events can re-enter the policy. Never invoke under the lock.
        foreach (var other in cancel) other.Stop();
        if (changed) Changed?.Invoke();
    }
}
