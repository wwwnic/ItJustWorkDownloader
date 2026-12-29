using System.Text.Json.Serialization;

namespace DownloadManager.App.Downloads;

/// <summary>Download states (see GLOSSARY.md). Serialised as strings.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DownloadState>))]
public enum DownloadState { Waiting, Downloading, Paused, Done, Failed }

/// <summary>Video: fetched by yt-dlp (Engine). File: a File Download fetched over HTTP (File Engine).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DownloadKind>))]
public enum DownloadKind { Video, File }

/// <summary>One Download in the Download List. Also the HTTP API's JSON shape (camelCase).</summary>
public sealed partial class Download
{
    // A pasted row keeps its requested mode until first transfer. Before the check it owns no files.
    [JsonIgnore] public string? BatchMode { get; set; }
    [JsonIgnore] public string? LinkUrl { get; set; }
    [JsonIgnore] public bool ForceDuplicate { get; set; }
    [JsonIgnore] public bool NeedsCheck => State != DownloadState.Done && BatchMode != null && OutputStem.Length == 0;
    public bool DuplicateWarning { get; set; }
    public long Id { get; set; }
    public long[] CollectionIds { get; set; } = [];
    public DateTimeOffset? WatchedAt { get; set; }
    public int ResumeSeconds { get; set; }
    public int PlaybackLength { get; set; }
    public DownloadKind Kind { get; set; } = DownloadKind.Video;
    public string? PageUrl { get; set; }
    // Top-level tab for an embedded video. Never used as a download or playback address.
    public string? WatchPageUrl { get; set; }
    public string? MediaUrl { get; set; }
    public string Title { get; set; } = "";
    public string FormatId { get; set; } = "";
    public string FormatLabel { get; set; } = "";
    // Keep the selected format's size separate from progress and the final muxed file.
    public long? SourceSizeBytes { get; set; }
    public bool SizeIsExact { get; set; }
    public double? DurationSeconds { get; set; }
    public DownloadState State { get; set; }
    /// <summary>0-100, null while the total size is unknown.</summary>
    public double? ProgressPercent { get; set; }
    public long DownloadedBytes { get; set; }
    public long? TotalBytes { get; set; }
    /// <summary>Only while Downloading.</summary>
    public double? SpeedBytesPerSecond { get; set; }
    /// <summary>Final file, set when Done.</summary>
    public string? FilePath { get; set; }
    public string? FileName => Path.GetFileName(FilePath);
    public bool FileAvailable { get; set; }
    /// <summary>Why it Failed (Failed only).</summary>
    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Connections chosen for this Download (1..16), or null to use the settings (files / streams).</summary>
    public int? ConnectionsOverride { get; set; }
    public bool UsesContinuousTransfer => Kind == DownloadKind.File
        && (Engine.FileEngine.IsAllDebrid(MediaUrl) || Engine.FileEngine.IsAllDebrid(Referrer));
    /// <summary>Connections fetching it right now (Downloading, when the App fetches it itself), else null.</summary>
    public int? Connections { get; set; }
    /// <summary>A player can read it now (Play / Copy link): it is a video or audio Download that is Done, or Downloading with its Tracks known.</summary>
    public bool Playable { get; set; }
    /// <summary>Playback Link (path on the App's address), when <see cref="Playable"/>.</summary>
    public string? PlayUrl { get; set; }
    /// <summary>What is on disk as merged fractions [from, to] of the video (main Track), when known.</summary>
    public IReadOnlyList<double[]>? Buffered { get; set; }

    /// <summary>
    /// Video: target path without extension, reserved at creation (sanitised title + clash suffix).
    /// Reuse it when Downloading it again so yt-dlp's --continue finds the partial files.
    /// File Download: the full target path (name with extension), reserved the same way.
    /// </summary>
    [JsonIgnore] public string OutputStem { get; set; } = "";
    [JsonIgnore] public bool FileReassigned { get; set; }

    /// <summary>
    /// Referer header to send. File Download: the page the download came from. Video fetched from its media URL:
    /// the Referer the player sent (hosting sites' servers check it). Null otherwise.
    /// </summary>
    [JsonIgnore] public string? Referrer { get; set; }

    /// <summary>Video fetched from its media URL: the Origin header the player sent, if any.</summary>
    [JsonIgnore] public string? Origin { get; set; }

    /// <summary>Cookie header for the file's or stream's site. Kept only until Done (never in the API).</summary>
    [JsonIgnore] public string? Cookies { get; set; }

    /// <summary>Browser user agent to send.</summary>
    [JsonIgnore] public string? UserAgent { get; set; }

    /// <summary>Order among Waiting Downloads (lowest starts first). Set each time it becomes Waiting.</summary>
    [JsonIgnore] public long WaitingOrder { get; set; }

    /// <summary>URL handed to the Engine: page URL, else media URL.</summary>
    [JsonIgnore] public string SourceUrl => !string.IsNullOrWhiteSpace(PageUrl) ? PageUrl : MediaUrl ?? "";

    public Download Clone() => (Download)MemberwiseClone();

    // ---- state machine (spec "Download state machine"); the Download Scheduler calls these ----

    /// <summary>User actions and the states allowing them. Pause / resume / retry are transitions.</summary>
    static readonly (string Action, string Done, DownloadState[] From)[] UserActions =
    [
        ("pause", "paused", [DownloadState.Downloading, DownloadState.Waiting]),
        ("resume", "resumed", [DownloadState.Paused]),
        ("retry", "retried", [DownloadState.Failed]),
        ("open-folder", "opened", [DownloadState.Done]),
        ("rename-file", "renamed", [DownloadState.Done]),
        ("locate-file", "located", [DownloadState.Done]),
        ("play", "played", Enum.GetValues<DownloadState>()),
        ("delete", "deleted", Enum.GetValues<DownloadState>()),
    ];

    /// <summary>What the user may do with this Download now (HTTP API action names, e.g. "pause").</summary>
    public IReadOnlyList<string> Actions => UserActions
        .Where(a => a.From.Contains(State) && (a.Action switch
        {
            "open-folder" or "rename-file" => FileAvailable,
            "locate-file" => !FileAvailable,
            "play" => CanPlay,
            _ => true,
        }))
        .Select(a => a.Action == "retry" && DuplicateWarning ? "force" : a.Action).ToList();

    /// <summary>Play is offered when a player can read it now, or when starting it will make it readable (a video or media file).</summary>
    [JsonIgnore] public bool CanPlay { get; set; }

    /// <summary>Downloading or Waiting → Paused (user; also App startup).</summary>
    /// <exception cref="InvalidTransitionException">Any other state.</exception>
    public void Pause()
    {
        Require("pause");
        State = DownloadState.Paused;
        SpeedBytesPerSecond = null;
    }

    /// <summary>Paused → Waiting at <paramref name="waitingOrder"/>.</summary>
    /// <exception cref="InvalidTransitionException">Not Paused.</exception>
    public void Resume(long waitingOrder)
    {
        Require("resume");
        Wait(waitingOrder);
    }

    /// <summary>Failed → Waiting at <paramref name="waitingOrder"/>, error cleared.</summary>
    /// <exception cref="InvalidTransitionException">Not Failed.</exception>
    public void Retry(long waitingOrder)
    {
        Require("retry");
        Wait(waitingOrder);
    }

    /// <summary>Waiting → Downloading (a slot freed).</summary>
    public void Start()
    {
        Expect(DownloadState.Waiting);
        State = DownloadState.Downloading;
    }

    /// <summary>Downloading → Done: <paramref name="filePath"/> complete, <paramref name="size"/> bytes.</summary>
    public void Finish(string filePath, long size)
    {
        Expect(DownloadState.Downloading);
        State = DownloadState.Done;
        FilePath = filePath;
        DownloadedBytes = size;
        TotalBytes = size;
        ProgressPercent = 100;
        SpeedBytesPerSecond = null;
    }

    /// <summary>Downloading → Failed, with why.</summary>
    public void Fail(string errorMessage)
    {
        Expect(DownloadState.Downloading);
        State = DownloadState.Failed;
        ErrorMessage = errorMessage;
        SpeedBytesPerSecond = null;
    }

    void Wait(long waitingOrder)
    {
        State = DownloadState.Waiting;
        WaitingOrder = waitingOrder;
        ErrorMessage = null;
        SpeedBytesPerSecond = null;
    }

    void Require(string action)
    {
        var a = UserActions.Single(x => x.Action == action);
        if (!a.From.Contains(State))
            throw new InvalidTransitionException(
                $"Only a {string.Join(" or ", a.From)} Download can be {a.Done} (this one is {State}).");
    }

    void Expect(DownloadState state)
    {
        if (State != state) throw new InvalidOperationException($"Download {Id} is {State}, expected {state}.");
    }
}

/// <summary>A user action the Download's current state doesn't allow (HTTP 409).</summary>
public sealed class InvalidTransitionException(string message) : Exception(message);
