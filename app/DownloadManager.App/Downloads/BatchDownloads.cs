using DownloadManager.App.Engine;
using DownloadManager.App.Http;
using Microsoft.AspNetCore.StaticFiles;

namespace DownloadManager.App.Downloads;

/// <summary>Prepare pasted links in order. Only the existing scheduler starts transfers.</summary>
internal static class BatchDownloads
{
    internal sealed record Request(string?[]? Urls, string Mode = "auto", bool Force = false);
    internal sealed record Item(int Line, string Status, string? Message = null, long? Id = null);
    static readonly FileExtensionContentTypeProvider Types = new();

    internal static async Task<IResult> AddAsync(Request body, DownloadScheduler scheduler, FormatLister formats,
        IFileEngine files, IHostApplicationLifetime lifetime)
    {
        if (body.Urls is not { Length: > 0 } || body.Mode is not ("auto" or "video" or "file"))
            return Results.BadRequest(new { message = "Provide URLs and choose Auto, Video or File." });

        // Once accepted, closing the side panel shouldn't discard the rest of the paste.
        var stopping = lifetime.ApplicationStopping;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<Item>();
        for (int i = 0; i < body.Urls.Length; i++)
        {
            stopping.ThrowIfCancellationRequested();
            var line = i + 1;
            var text = body.Urls[i]?.Trim();
            if (string.IsNullOrEmpty(text)) continue;
            if (text.Any(char.IsWhiteSpace) || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length != 0)
            {
                results.Add(new(line, "invalid", "Use one HTTP or HTTPS address per line."));
                continue;
            }
            if (!seen.Add(uri.AbsoluteUri))
            {
                results.Add(new(line, "repeated", "Repeated in this list."));
                continue;
            }

            try
            {
                var file = body.Mode == "file" || (body.Mode == "auto" && LooksLikeFile(uri));
                var result = await PrepareAsync(text, file, body.Force, scheduler, formats, files, stopping);
                if (result.Duplicate is { } duplicate)
                {
                    var reason = duplicate.Possible ? "Possible duplicate" : "Already in the list";
                    results.Add(new(line, "duplicate", $"{reason} — {duplicate.Title}", duplicate.Download?.Id));
                }
                else results.Add(new(line, "added", Id: result.Download!.Id));
            }
            catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
            {
                results.Add(new(line, "failed", "The site took too long to answer."));
            }
            catch (Exception e) when (e is EngineException or IOException or HttpRequestException or UnauthorizedAccessException)
            {
                results.Add(new(line, "failed", e.Message));
            }
        }
        return Results.Ok(results);
    }

    static bool LooksLikeFile(Uri uri)
    {
        var path = uri.AbsolutePath;
        if (FileEngine.IsAllDebrid(uri.AbsoluteUri) && path.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase))
            return true;
        // Leave streaming manifests and video links to the format picker.
        if (QuickFormats.ShapeOf(uri.AbsoluteUri, null) != null ||
            path.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)) return false;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".7z" or ".rar" or ".bin" or ".iso" or ".apk" => true,
            _ => Types.TryGetContentType(path, out var type) && type is not ("text/html" or "application/xhtml+xml"),
        };
    }

    static async Task<CreateResult> PrepareAsync(string url, bool file, bool force, DownloadScheduler scheduler,
        FormatLister formats, IFileEngine files, CancellationToken stopping)
    {
        if (!force && scheduler.AlreadyDownloadedFile(null, url) is { } existing)
            return new(null, existing);
        if (file)
        {
            var request = new FileRequest(url, null, null, null);
            var probe = await files.ProbeAsync(request, stopping);
            if (probe.ContentType is "text/html" or "application/xhtml+xml" && probe.FileName is null)
                throw new EngineException("This link returned a web page. Try Video or use the extension.");
            return scheduler.CreateFile(new(request, null, null, probe, Force: force));
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        deadline.CancelAfter(FormatLister.Deadline);
        var outcome = await formats.ListAsync(url, null, null, null, deadline.Token);
        if (outcome.Response is not { } listing || listing.Formats.Count == 0)
            throw new EngineException(outcome.Error ?? "No video found. Try File or use the extension.");
        // The picker orders formats by height, best first, then audio only.
        var best = listing.Formats[0];
        return scheduler.Create(new(url, null, best.Id, best.Label, listing.Title, force,
            SourceSizeBytes: best.ApproxSizeBytes, SizeIsExact: best.SizeIsExact, DurationSeconds: best.DurationSeconds));
    }
}
