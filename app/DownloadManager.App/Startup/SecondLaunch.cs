namespace DownloadManager.App.Startup;

/// <summary>A second App found the first one running: open the first one's download list, then exit.</summary>
public static class SecondLaunch
{
    public static string ListUrl(int port) => $"http://127.0.0.1:{port}/";

    /// <summary>
    /// Opens the running App's page once it answers (it may still be starting). Gives up after
    /// <paramref name="wait"/>; never throws.
    /// </summary>
    public static async Task<bool> OpenListAsync(string? settingsPath, IShellOpener opener,
        Func<int, CancellationToken, Task<bool>>? answers = null, TimeSpan? wait = null)
    {
        try
        {
            var path = Path.GetFullPath(string.IsNullOrWhiteSpace(settingsPath) ? Settings.SettingsStore.DefaultFilePath() : settingsPath);
            var port = NativeHost.ReadPort(path);
            answers ??= NativeHost.AnswersAsync;
            var deadline = DateTime.UtcNow + (wait ?? TimeSpan.FromSeconds(10));
            while (true)
            {
                if (await answers(port, CancellationToken.None))
                {
                    opener.Open(ListUrl(port));
                    return true;
                }
                if (DateTime.UtcNow >= deadline) return false;
                await Task.Delay(250);
            }
        }
        catch (Exception) { return false; }
    }
}
