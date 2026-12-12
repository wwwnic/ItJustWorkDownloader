using System.Globalization;
using System.Text.RegularExpressions;

namespace DownloadManager.App.Engine;

/// <summary>How a stream piece is encrypted: none, or AES-128 (CBC, PKCS7) with the key at <see cref="KeyUrl"/>.</summary>
public sealed record HlsKey(string KeyUrl, byte[]? Iv);

/// <summary>One piece of a stream (an HLS segment or a DASH fragment): where it is and how long it plays.</summary>
/// <param name="Range">Bytes of <paramref name="Url"/> holding it ([From, To]), or null for the whole file.</param>
/// <param name="Discontinuity">A new timeline starts with it (HLS #EXT-X-DISCONTINUITY).</param>
/// <param name="Key">AES-128 key, or null when not encrypted.</param>
/// <param name="Sequence">Media sequence number (the default AES IV).</param>
public sealed record StreamPiece(string Url, (long From, long To)? Range, double Duration, bool Discontinuity = false,
    HlsKey? Key = null, long Sequence = 0);

/// <summary>A VOD HLS media playlist read by the App: its pieces in order and the init segment (fMP4).</summary>
public sealed record HlsMedia(IReadOnlyList<StreamPiece> Pieces, StreamPiece? Init);

/// <summary>Reads HLS media playlists. Anything the App can't fetch itself is refused (the caller uses yt-dlp).</summary>
public static partial class HlsPlaylist
{
    /// <exception cref="StreamUnsupportedException">A live or master playlist, an unknown key method, or no pieces.</exception>
    public static HlsMedia Parse(string text, Uri baseUrl)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0 || lines[0] != "#EXTM3U") throw new StreamUnsupportedException("not an HLS playlist");
        if (lines.Any(l => l.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal)))
            throw new StreamUnsupportedException("a master playlist");
        if (!lines.Contains("#EXT-X-ENDLIST")) throw new StreamUnsupportedException("a live stream");

        var pieces = new List<StreamPiece>();
        StreamPiece? init = null;
        long sequence = 0;
        double duration = 0;
        bool discontinuity = false;
        HlsKey? key = null;
        (long Length, long? Offset)? byteRange = null;
        long nextOffset = 0;
        string? lastUrl = null;

        foreach (var line in lines)
        {
            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.Ordinal))
                sequence = long.Parse(line[22..], CultureInfo.InvariantCulture);
            else if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
                duration = double.Parse(line[8..].Split(',')[0], CultureInfo.InvariantCulture);
            else if (line == "#EXT-X-DISCONTINUITY")
                discontinuity = true;
            else if (line.StartsWith("#EXT-X-BYTERANGE:", StringComparison.Ordinal))
                byteRange = ParseByteRange(line[17..]);
            else if (line.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal))
            {
                var a = Attributes(line[11..]);
                var method = a.GetValueOrDefault("METHOD", "NONE");
                if (method == "NONE") key = null;
                else if (method == "AES-128" && a.TryGetValue("URI", out var uri))
                    key = new HlsKey(WebUrl(baseUrl, uri), a.TryGetValue("IV", out var iv) ? ParseIv(iv) : null);
                else throw new StreamUnsupportedException($"stream encrypted with {method}");
                if (a.TryGetValue("KEYFORMAT", out var format) && format != "identity")
                    throw new StreamUnsupportedException($"stream key format {format}");
            }
            else if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal))
            {
                if (pieces.Count > 0) throw new StreamUnsupportedException("a stream whose init segment changes");
                var a = Attributes(line[11..]);
                if (!a.TryGetValue("URI", out var uri)) throw new StreamUnsupportedException("init segment without address");
                (long From, long To)? range = null;
                if (a.TryGetValue("BYTERANGE", out var br) && ParseByteRange(br) is { } r)
                    range = (r.Offset ?? 0, (r.Offset ?? 0) + r.Length - 1);
                init = new StreamPiece(WebUrl(baseUrl, uri), range, 0, Key: key);
            }
            else if (!line.StartsWith('#'))
            {
                var url = WebUrl(baseUrl, line);
                (long From, long To)? range = null;
                if (byteRange is { } r)
                {
                    var from = r.Offset ?? (url == lastUrl ? nextOffset : 0);
                    range = (from, from + r.Length - 1);
                    nextOffset = from + r.Length;
                }
                pieces.Add(new StreamPiece(url, range, duration, discontinuity, key, sequence));
                lastUrl = url;
                sequence++;
                duration = 0;
                discontinuity = false;
                byteRange = null;
            }
        }
        if (pieces.Count == 0) throw new StreamUnsupportedException("an empty playlist");
        return new HlsMedia(pieces, init);
    }

    /// <summary>An address in the playlist, resolved; anything but http(s) (data:, ftp:, file:...) is left to yt-dlp.</summary>
    internal static string WebUrl(Uri baseUrl, string reference)
    {
        if (!Uri.TryCreate(baseUrl, reference, out var url) || url.Scheme is not ("http" or "https"))
            throw new StreamUnsupportedException("a stream with a non-web address");
        return url.AbsoluteUri;
    }

    static (long Length, long? Offset) ParseByteRange(string s)
    {
        var at = s.IndexOf('@');
        var (length, offset) = at < 0
            ? (long.Parse(s, CultureInfo.InvariantCulture), (long?)null)
            : (long.Parse(s[..at], CultureInfo.InvariantCulture), long.Parse(s[(at + 1)..], CultureInfo.InvariantCulture));
        if (length <= 0 || offset < 0) throw new StreamUnsupportedException("a stream with an empty byte range");
        return (length, offset);
    }

    static byte[] ParseIv(string s)
    {
        var hex = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s[2..] : s;
        var bytes = Convert.FromHexString(hex.PadLeft(32, '0'));
        if (bytes.Length != 16) throw new StreamUnsupportedException("a stream with an unreadable IV");
        return bytes;
    }

    /// <summary>The 16-byte IV of a piece: its own, else its media sequence number (big-endian).</summary>
    public static byte[] IvOf(StreamPiece piece)
    {
        if (piece.Key?.Iv is { } iv) return iv;
        var bytes = new byte[16];
        var seq = piece.Sequence;
        for (int i = 15; i >= 8; i--) { bytes[i] = (byte)(seq & 0xFF); seq >>= 8; }
        return bytes;
    }

    internal static Dictionary<string, string> Attributes(string s)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in AttributeRegex().Matches(s))
            result[m.Groups[1].Value] = m.Groups[2].Value.Trim('"');
        return result;
    }

    [GeneratedRegex(@"([A-Z0-9\-]+)=(""[^""]*""|[^,]*)")]
    private static partial Regex AttributeRegex();
}

/// <summary>A stream the App can't fetch itself (live, DRM, unknown protocol): yt-dlp downloads it instead.</summary>
public sealed class StreamUnsupportedException(string reason) : Exception($"The App can't read this stream itself: {reason}");
