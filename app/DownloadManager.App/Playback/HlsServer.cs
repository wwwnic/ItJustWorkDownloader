using DownloadManager.App.Downloads;

namespace DownloadManager.App.Playback;

/// <summary>Local HLS for streams (Fragment Tracks): filled in by ticket 04.</summary>
public static class HlsServer
{
    public static Task<bool> TryServeAsync(long id, string rest, HttpContext ctx, DownloadScheduler s) => Task.FromResult(false);
}
