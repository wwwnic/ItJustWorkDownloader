using DownloadManager.App.Engine;
using DownloadManager.Tests.Support;

namespace DownloadManager.Tests;

public class ActiveHttpHoldTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Refusal_interrupts_an_open_body_and_ranges_resume_from_the_checkpoint(bool ranges)
    {
        await using var server = new FileServer();
        using var folder = new AppFactory();
        var file = new ServedFile { Content = FileServer.RandomBytes(512 * 1024), AcceptRanges = ranges, BytesPerSecond = 32768, ETag = "\"stable\"" };
        var url = server.Serve("/large", file);
        var refused = server.Serve("/limited", new ServedFile { Status = 429 });
        var sites = new SitePolicy(TimeProvider.System);
        using var engine = new FileEngine(sites);
        var path = Path.Combine(folder.RootDir, "large.bin");
        var progress = new ProgressSink();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task Download() => engine.DownloadAsync(new FileRequest(url, null, null, null), path, progress, ct: timeout.Token);
        var active = Download();
        await progress.Started.Task.WaitAsync(timeout.Token);
        var error = await Assert.ThrowsAsync<EngineException>(() =>
            engine.ProbeAsync(new FileRequest(refused, null, null, null), timeout.Token));
        Assert.Equal(429, error.StatusCode);
        await Assert.ThrowsAsync<SiteHeldException>(() => active.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(File.Exists(FileEngine.PartPath(path)));
        var saved = progress.Done;
        Assert.InRange(saved, 1, file.Content.Length - 1);
        file.BytesPerSecond = null;
        Assert.True(sites.Resume(new Uri(url).Host));
        await Download();
        if (ranges) Assert.StartsWith($"bytes={saved}-", server.Requests("/large").Last().Range);
        Assert.Equal(file.Content, File.ReadAllBytes(path));
    }

    sealed class ProgressSink : IProgress<DownloadProgress>
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public long Done { get; private set; }
        public void Report(DownloadProgress value)
        {
            Done = value.DownloadedBytes;
            if (Done > 0) Started.TrySetResult();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Streaming_trial_releases_on_headers_and_distinguishes_user_cancellation(bool user)
    {
        await using var server = new FileServer();
        var url = server.Serve("/piece", new ServedFile { Content = new byte[65536], BytesPerSecond = 1024 });
        var sites = new SitePolicy(TimeProvider.System);
        using var engine = new FileEngine(sites);
        using (var refusal = sites.Begin(url, default)) refusal.Report(429);
        Assert.True(sites.Resume(new Uri(url).Host));
        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bytes = 0;
        var transfer = engine.GetBytesAsync(new FileRequest(url, null, null, null), null, 65536,
            n => { bytes += n; started.TrySetResult(); }, cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var other = sites.Begin(url, default);
        if (user)
        {
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transfer.WaitAsync(TimeSpan.FromSeconds(3)));
        }
        else
        {
            other.Report(429);
            await Assert.ThrowsAsync<SiteHeldException>(() => transfer.WaitAsync(TimeSpan.FromSeconds(3)));
        }
        Assert.Equal(0, bytes);
    }
}
