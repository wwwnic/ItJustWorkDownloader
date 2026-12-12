using System.Net;
using System.Net.Sockets;
using DownloadManager.App.Engine;
using DownloadManager.App.Playback;
using DownloadManager.App.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace DownloadManager.Tests;

/// <summary>Fixes from the watch-while-downloading code review (findings 6, 9, 10).</summary>
public class ReviewFixes2Tests
{
    [Theory]
    [InlineData(@"C:\Program Files\VideoLAN\VLC\vlc.exe", true, true)]
    [InlineData(@"C:\tools\VLC.EXE", true, true)]
    [InlineData(@"C:\tools\vlc.cmd", true, false)]  // cmd.exe would read a site's video title again
    [InlineData(@"C:\tools\vlc.bat", true, false)]
    [InlineData(@"C:\tools\vlc", true, false)]
    [InlineData("/usr/bin/vlc", false, true)]
    [InlineData("/home/me/vlc.sh", false, true)]    // arguments reach the program as they are
    public void Windows_starts_only_an_exe_as_the_player(string path, bool windows, bool allowed) =>
        Assert.Equal(allowed, VlcLauncher.IsSafePlayer(path, windows));

    [Fact]
    public void A_cmd_vlc_path_counts_as_vlc_not_found_on_windows()
    {
        if (!OperatingSystem.IsWindows()) return;
        var cmd = Path.Combine(Path.GetTempPath(), $"vlc-{Guid.NewGuid():N}.cmd");
        File.WriteAllText(cmd, "@echo off");
        try { Assert.Null(new VlcLauncher(new AppSettings { VlcPath = cmd }, NullLogger<VlcLauncher>.Instance).Find()); }
        finally { File.Delete(cmd); }
    }

    [Theory]
    [InlineData("#EXT-X-KEY:METHOD=AES-128,URI=\"data:text/plain;base64,AAAAAAAAAAAAAAAAAAAAAA==\"\n#EXTINF:1,\na.ts")]
    [InlineData("#EXTINF:1,\nftp://cdn.test/a.ts")]
    [InlineData("#EXT-X-MAP:URI=\"file:///etc/passwd\"\n#EXTINF:1,\na.m4s")]
    [InlineData("#EXT-X-BYTERANGE:0@0\n#EXTINF:1,\na.ts")]
    public void Addresses_and_ranges_the_app_cannot_fetch_are_left_to_yt_dlp(string body) =>
        Assert.Throws<StreamUnsupportedException>(() =>
            HlsPlaylist.Parse($"#EXTM3U\n#EXT-X-TARGETDURATION:1\n{body}\n#EXT-X-ENDLIST\n", new Uri("https://cdn.test/v/index.m3u8")));

    [Fact]
    public async Task A_server_that_never_answers_fails_the_request_instead_of_holding_it()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var accepted = new List<TcpClient>();
        _ = Task.Run(async () => { try { while (true) accepted.Add(await silent.AcceptTcpClientAsync()); } catch { } });
        using var engine = new FileEngine { AnswerTimeout = TimeSpan.FromMilliseconds(200) };
        var url = $"http://127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}/a.ts";

        var started = DateTime.UtcNow;
        var e = await Assert.ThrowsAsync<EngineException>(() =>
            engine.GetBytesAsync(new FileRequest(url, null, null, null), null, 1000, null, CancellationToken.None));

        Assert.Contains("did not answer", e.Message);
        Assert.InRange(DateTime.UtcNow - started, TimeSpan.Zero, TimeSpan.FromSeconds(15));
        foreach (var c in accepted) c.Dispose();
    }
}
