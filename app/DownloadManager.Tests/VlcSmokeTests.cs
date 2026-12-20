using System.Diagnostics;
using System.Text;
using DownloadManager.App.Downloads;
using DownloadManager.App.Playback;
using DownloadManager.App.Settings;
using DownloadManager.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DownloadManager.Tests;

// Opt in with DM_TEST_VLC set to the VLC executable. Isolated launch with silent audio and no UI.
public class VlcSmokeTests
{
    sealed class SilentPlayer : IPlayerLauncher, IDisposable
    {
        readonly VlcLauncher vlc = new(new AppSettings(), NullLogger<VlcLauncher>.Instance);
        readonly HttpClient client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        Process? owned;
        public string? Find() => Environment.GetEnvironmentVariable("DM_TEST_VLC");

        public Process? Open(string player, string source, string? slaveUrl, string? title, IReadOnlyList<string> options)
        {
            string Value(string prefix) => options.Single(s => s.StartsWith(prefix))[prefix.Length..];
            client.BaseAddress = new Uri($"http://127.0.0.1:{Value("--http-port=")}/requests/");
            var auth = Encoding.ASCII.GetBytes(":" + Value("--http-password="));
            client.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(auth));
            var process = vlc.Open(player, source, null, null,
                [.. options, "--intf=dummy", "--aout=dummy", "--no-video", "--play-and-exit"]);
            owned = Process.GetProcessById(process!.Id);
            return process;
        }

        public Task Seek(int seconds) => client.GetStringAsync($"status.json?command=seek&val={seconds}");
        public void Dispose()
        {
            client.Dispose();
            if (owned is { HasExited: false }) { owned.Kill(); owned.WaitForExit(); }
            owned?.Dispose();
        }
    }

    [Fact]
    public async Task Vlc_resumes_then_follows_backward_and_forward_seeks()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DM_TEST_VLC"))) return;
        using var app = new AppFactory();
        using var player = new SilentPlayer();
        if (player.Find() is not { Length: > 0 } exe) return;
        var store = app.Services.GetRequiredService<DownloadStore>();
        var tracker = app.Services.GetRequiredService<PlaybackTracker>();
        var path = Path.Combine(app.RootDir, "silent sample.wav");
        using (var wav = new BinaryWriter(File.Create(path)))
        {
            const int size = 8000 * 240;
            wav.Write("RIFF"u8); wav.Write(size + 36); wav.Write("WAVEfmt "u8); wav.Write(16);
            wav.Write((short)1); wav.Write((short)1); wav.Write(8000); wav.Write(8000);
            wav.Write((short)1); wav.Write((short)8); wav.Write("data"u8); wav.Write(size);
            wav.Write(Enumerable.Repeat((byte)128, size).ToArray());
        }
        var row = new Download { State = DownloadState.Done, FilePath = path, Title = "silent", CreatedAt = DateTimeOffset.UtcNow };
        store.Insert(row);
        store.SavePosition(row.Id, 40, 240);
        async Task WaitFor(Func<Download, bool> ok)
        {
            for (var i = 0; i < 100; i++)
            {
                if (ok(store.Get(row.Id)!)) return;
                await Task.Delay(100);
            }
            Assert.Fail($"Last saved position {store.Get(row.Id)!.ResumeSeconds}");
        }
        tracker.Launch(player, exe, row, path, null, null, false);
        await WaitFor(d => d.ResumeSeconds is >= 25 and < 35);
        await player.Seek(12);
        await WaitFor(d => d.ResumeSeconds is >= 12 and < 25);
        await player.Seek(229);
        await WaitFor(d => d.WatchedAt != null && d.ResumeSeconds == 0);
        await player.Seek(35);
        await WaitFor(d => d.WatchedAt == null && d.ResumeSeconds is >= 35 and < 45);
    }
}
