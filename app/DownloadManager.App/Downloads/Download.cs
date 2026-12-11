using System.Text.Json.Serialization;

namespace DownloadManager.App.Downloads;

/// <summary>Download states (see GLOSSARY.md). Serialised as strings.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DownloadState>))]
public enum DownloadState { Waiting, Downloading, Paused, Done, Failed }

/// <summary>One Download in the Download List. Also the HTTP API's JSON shape (camelCase).</summary>
public sealed class Download
{
    public long Id { get; set; }
    public string? PageUrl { get; set; }
    public string? MediaUrl { get; set; }
    public string Title { get; set; } = "";
    public string FormatId { get; set; } = "";
    public string FormatLabel { get; set; } = "";
    public DownloadState State { get; set; }
    /// <summary>0-100, null while the total size is unknown.</summary>
    public double? ProgressPercent { get; set; }
    public long DownloadedBytes { get; set; }
    public long? TotalBytes { get; set; }
    /// <summary>Only while Downloading.</summary>
    public double? SpeedBytesPerSecond { get; set; }
    /// <summary>Final file, set when Done.</summary>
    public string? FilePath { get; set; }
    /// <summary>Why it Failed (Failed only).</summary>
    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Target path without extension, reserved at creation (sanitised title + clash suffix).
    /// Reuse it when running the Download again so yt-dlp's --continue finds the partial files.
    /// </summary>
    [JsonIgnore] public string OutputStem { get; set; } = "";

    /// <summary>Position in the Waiting queue (lowest starts first). Set each time it becomes Waiting.</summary>
    [JsonIgnore] public long QueueOrder { get; set; }

    /// <summary>URL handed to the Engine: page URL, else media URL.</summary>
    [JsonIgnore] public string SourceUrl => !string.IsNullOrWhiteSpace(PageUrl) ? PageUrl : MediaUrl ?? "";

    public Download Clone() => (Download)MemberwiseClone();
}
