using DownloadManager.App.Engine;
using Microsoft.AspNetCore.StaticFiles;

namespace DownloadManager.App.Downloads;

/// <summary>Validate locally before queuing a paste. The scheduler alone contacts sites.</summary>
internal static class BatchDownloads
{
    internal sealed record Request(string?[]? Urls, string Mode = "auto", bool Force = false, long? CollectionId = null);
    internal sealed record Item(int Line, string Status, string? Message = null, long? Id = null);
    static readonly FileExtensionContentTypeProvider Types = new();

    internal sealed record Link(int Line, string Url, string Label, DownloadKind Kind);

    internal static IResult Add(Request body, DownloadScheduler scheduler)
    {
        if (body.Urls is not { Length: > 0 } || body.Mode is not ("auto" or "video" or "file"))
            return Results.BadRequest(new { message = "Provide URLs and choose Auto, Video or File." });

        var links = new List<Link>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<Item>();
        for (int i = 0; i < body.Urls.Length; i++)
        {
            var line = i + 1;
            var text = body.Urls[i]?.Trim();
            if (string.IsNullOrEmpty(text)) continue;
            if (text.Any(char.IsWhiteSpace) || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length != 0)
            {
                results.Add(new(line, "invalid", "Use one HTTP or HTTPS address per line."));
                continue;
            }
            if (!seen.Add(DuplicateKey.For(uri.AbsoluteUri)!))
            {
                results.Add(new(line, "repeated", "Repeated in this list."));
                continue;
            }

            var file = body.Mode == "file" || (body.Mode == "auto" && LooksLikeFile(uri));
            links.Add(new(line, text, uri.GetLeftPart(UriPartial.Path), file ? DownloadKind.File : DownloadKind.Video));
        }
        results.AddRange(scheduler.Enqueue(links, body.Mode, body.Force, body.CollectionId));
        return Results.Ok(results.OrderBy(row => row.Line));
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
}
