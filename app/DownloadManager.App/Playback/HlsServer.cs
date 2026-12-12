using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DownloadManager.App.Downloads;
using DownloadManager.App.Engine;

namespace DownloadManager.App.Playback;

/// <summary>
/// Local HLS for streams (Fragment Tracks), so VLC plays them while they download: "index.m3u8" (the media playlist of
/// a single Track, or a master playlist with the sound as an audio rendition), "t{n}.m3u8" (VOD media playlist of one
/// Track), "t{n}/init.mp4" and "t{n}/{i}.ts|.m4s" (Fragments, served from disk; a missing one moves the Track's Play
/// Position there and waits for it).
/// </summary>
public static partial class HlsServer
{
    const string PlaylistType = "application/vnd.apple.mpegurl";

    public static async Task<bool> TryServeAsync(long id, string rest, HttpContext ctx, DownloadScheduler s)
    {
        if (s.PlaybackOf(id) is not { } p || !p.Tracks.Any(t => t is FragmentTrack)) return false;
        var tracks = p.Tracks;

        if (rest == "index.m3u8")
        {
            var fragments = tracks.Select((t, i) => (Track: t as FragmentTrack, Index: i)).Where(x => x.Track is not null).ToList();
            if (fragments.Count == 1)
                await WriteTextAsync(ctx, MediaPlaylist(fragments[0].Track!, fragments[0].Index));
            else
                await WriteTextAsync(ctx, MasterPlaylist(tracks));
            return true;
        }
        if (MediaRoute().Match(rest) is { Success: true } m && Fragments(tracks, m) is var (track, n) && track is not null)
        {
            await WriteTextAsync(ctx, MediaPlaylist(track, n));
            return true;
        }
        if (InitRoute().Match(rest) is { Success: true } im && Fragments(tracks, im) is var (initTrack, _) && initTrack?.InitPath is { } init)
        {
            await Results.File(init, "video/mp4", enableRangeProcessing: true).ExecuteAsync(ctx);
            return true;
        }
        if (FragmentRoute().Match(rest) is { Success: true } fm && Fragments(tracks, fm) is var (fragTrack, _) && fragTrack is not null
            && int.TryParse(fm.Groups["i"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < fragTrack.Count)
        {
            await ServeFragmentAsync(id, fragTrack, index, ctx, s);
            return true;
        }
        return false;
    }

    static (FragmentTrack? Track, int Index) Fragments(IReadOnlyList<PlaybackTrack> tracks, Match m) =>
        int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < tracks.Count
            ? (tracks[n] as FragmentTrack, n) : (null, -1);

    [GeneratedRegex(@"^t(?<n>\d{1,2})\.m3u8$")] private static partial Regex MediaRoute();
    [GeneratedRegex(@"^t(?<n>\d{1,2})/init\.mp4$")] private static partial Regex InitRoute();
    [GeneratedRegex(@"^t(?<n>\d{1,2})/(?<i>\d{1,7})\.(?:ts|m4s)$")] private static partial Regex FragmentRoute();

    /// <summary>Master playlist: the picture Track as the variant, the sound Track as its default audio rendition.</summary>
    internal static string MasterPlaylist(IReadOnlyList<PlaybackTrack> tracks)
    {
        var video = Index(tracks, t => t.Content != TrackContent.Audio);
        var audio = Index(tracks, t => t.Content == TrackContent.Audio);
        var sb = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-INDEPENDENT-SEGMENTS\n");
        if (audio >= 0)
            sb.Append($"#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"sound\",NAME=\"Sound\",DEFAULT=YES,AUTOSELECT=YES,URI=\"t{audio}.m3u8\"\n");
        sb.Append("#EXT-X-STREAM-INF:BANDWIDTH=5000000").Append(audio >= 0 ? ",AUDIO=\"sound\"" : "").Append('\n');
        sb.Append($"t{Math.Max(0, video)}.m3u8\n");
        return sb.ToString();
    }

    static int Index(IReadOnlyList<PlaybackTrack> tracks, Func<PlaybackTrack, bool> match)
    {
        for (int i = 0; i < tracks.Count; i++)
            if (tracks[i] is FragmentTrack && match(tracks[i])) return i;
        return -1;
    }

    /// <summary>VOD media playlist of Track <paramref name="n"/>: every Fragment listed from the start (the whole video seeks).</summary>
    internal static string MediaPlaylist(FragmentTrack track, int n)
    {
        var known = track.Durations.Where(d => d > 0).ToList();
        var fallback = known.Count > 0 ? known.Average() : 2.0;
        var durations = track.Durations.Select(d => d > 0 ? d : fallback).ToList();
        var target = (int)Math.Ceiling(durations.Max());
        var ext = track.FragmentedMp4 ? ".m4s" : ".ts";
        var sb = new StringBuilder("#EXTM3U\n")
            .Append(track.FragmentedMp4 ? "#EXT-X-VERSION:7\n" : "#EXT-X-VERSION:3\n")
            .Append(CultureInfo.InvariantCulture, $"#EXT-X-TARGETDURATION:{target}\n")
            .Append("#EXT-X-MEDIA-SEQUENCE:0\n#EXT-X-PLAYLIST-TYPE:VOD\n");
        if (track.InitPath is not null) sb.Append($"#EXT-X-MAP:URI=\"t{n}/init.mp4\"\n");
        for (int i = 0; i < durations.Count; i++)
        {
            if (track.Discontinuities[i] && i > 0) sb.Append("#EXT-X-DISCONTINUITY\n");
            sb.Append(CultureInfo.InvariantCulture, $"#EXTINF:{durations[i]:0.000###},\n").Append($"t{n}/{i}{ext}\n");
        }
        return sb.Append("#EXT-X-ENDLIST\n").ToString();
    }

    static Task WriteTextAsync(HttpContext ctx, string text)
    {
        ctx.Response.ContentType = PlaylistType;
        var bytes = Encoding.UTF8.GetBytes(text);
        ctx.Response.ContentLength = bytes.Length;
        return HttpMethods.IsHead(ctx.Request.Method) ? Task.CompletedTask : ctx.Response.Body.WriteAsync(bytes).AsTask();
    }

    /// <summary>One Fragment: from disk, else the connections go there first and the answer waits for it.</summary>
    static async Task ServeFragmentAsync(long id, FragmentTrack track, int index, HttpContext ctx, DownloadScheduler s)
    {
        var ct = ctx.RequestAborted;
        if (!track.IsDone(index))
        {
            track.MoveTo(index);
            while (!track.IsDone(index))
            {
                // Stopped (paused, failed, deleted) while the player waits: it gets a 404 and stops or asks again.
                if (!PlaybackEndpoints.StillServed(s, id, track)) { ctx.Response.StatusCode = 404; return; }
                await track.Changed.WaitAsync(TimeSpan.FromSeconds(1), ct);
            }
        }
        else track.MoveTo(index); // the Play Position follows the player
        var type = track.FragmentedMp4 ? "video/iso.segment" : "video/mp2t";
        await Results.File(track.FragmentPath(index), type, enableRangeProcessing: true).ExecuteAsync(ctx);
    }
}
