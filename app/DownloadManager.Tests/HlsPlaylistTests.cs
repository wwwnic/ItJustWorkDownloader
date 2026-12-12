using DownloadManager.App.Engine;

namespace DownloadManager.Tests;

/// <summary>Reading HLS media playlists (watch-while-downloading 03).</summary>
public class HlsPlaylistTests
{
    static readonly Uri Base = new("https://cdn.test/v/720/index.m3u8");

    [Fact]
    public void Pieces_keep_their_order_durations_and_addresses()
    {
        var m = HlsPlaylist.Parse("""
            #EXTM3U
            #EXT-X-TARGETDURATION:4
            #EXT-X-MEDIA-SEQUENCE:7
            #EXTINF:4.0,
            a.ts
            #EXT-X-DISCONTINUITY
            #EXTINF:3.5,title
            /other/b.ts
            #EXTINF:2,
            https://elsewhere.test/c.ts?sig=1
            #EXT-X-ENDLIST
            """, Base);

        Assert.Null(m.Init);
        Assert.Equal(["https://cdn.test/v/720/a.ts", "https://cdn.test/other/b.ts", "https://elsewhere.test/c.ts?sig=1"],
            m.Pieces.Select(p => p.Url));
        Assert.Equal([4.0, 3.5, 2.0], m.Pieces.Select(p => p.Duration));
        Assert.Equal([false, true, false], m.Pieces.Select(p => p.Discontinuity));
        Assert.Equal([7L, 8L, 9L], m.Pieces.Select(p => p.Sequence));
    }

    [Fact]
    public void Byte_ranges_continue_from_the_previous_piece_of_the_same_file()
    {
        var m = HlsPlaylist.Parse("""
            #EXTM3U
            #EXT-X-MAP:URI="all.mp4",BYTERANGE="800@0"
            #EXTINF:2,
            #EXT-X-BYTERANGE:1000@800
            all.mp4
            #EXTINF:2,
            #EXT-X-BYTERANGE:500
            all.mp4
            #EXT-X-ENDLIST
            """, Base);

        Assert.Equal((0L, 799L), m.Init!.Range);
        Assert.Equal([(800L, 1799L), (1800L, 2299L)], m.Pieces.Select(p => p.Range!.Value));
    }

    [Fact]
    public void Aes128_keys_and_ivs_apply_until_changed()
    {
        var m = HlsPlaylist.Parse("""
            #EXTM3U
            #EXT-X-MEDIA-SEQUENCE:258
            #EXT-X-KEY:METHOD=AES-128,URI="k1"
            #EXTINF:2,
            a.ts
            #EXT-X-KEY:METHOD=AES-128,URI="https://keys.test/k2",IV=0x0102
            #EXTINF:2,
            b.ts
            #EXT-X-KEY:METHOD=NONE
            #EXTINF:2,
            c.ts
            #EXT-X-ENDLIST
            """, Base);

        Assert.Equal("https://cdn.test/v/720/k1", m.Pieces[0].Key!.KeyUrl);
        Assert.Equal([.. new byte[14], 1, 2], HlsPlaylist.IvOf(m.Pieces[0])); // sequence 258 = 0x0102
        Assert.Equal("https://keys.test/k2", m.Pieces[1].Key!.KeyUrl);
        Assert.Equal([.. new byte[14], 1, 2], HlsPlaylist.IvOf(m.Pieces[1]));
        Assert.Null(m.Pieces[2].Key);
    }

    [Theory]
    [InlineData("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\nv.m3u8\n")]                                  // master
    [InlineData("#EXTM3U\n#EXTINF:2,\na.ts\n")]                                                           // live (no end)
    [InlineData("#EXTM3U\n#EXT-X-KEY:METHOD=SAMPLE-AES,URI=\"k\"\n#EXTINF:2,\na.ts\n#EXT-X-ENDLIST\n")] // DRM-like
    [InlineData("#EXTM3U\n#EXT-X-KEY:METHOD=AES-128,URI=\"k\",KEYFORMAT=\"com.apple.streamingkeydelivery\"\n#EXTINF:2,\na.ts\n#EXT-X-ENDLIST\n")]
    [InlineData("#EXTM3U\n#EXT-X-ENDLIST\n")]                                                              // empty
    [InlineData("<html>not a playlist</html>")]
    public void Playlists_the_app_cannot_fetch_itself_are_refused(string text) =>
        Assert.Throws<StreamUnsupportedException>(() => HlsPlaylist.Parse(text, Base));
}
