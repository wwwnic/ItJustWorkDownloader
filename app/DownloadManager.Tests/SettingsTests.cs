using System.Net;
using System.Text.Json;
using DownloadManager.Tests.Support;

namespace DownloadManager.Tests;

public class SettingsTests
{
    [Fact]
    public async Task First_run_generates_a_token_that_survives_a_restart()
    {
        var rootDir = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        try
        {
            string token;
            using (var first = new AppFactory(rootDir: rootDir))
            {
                token = first.Token;
                Assert.False(string.IsNullOrWhiteSpace(token));
                using var firstClient = first.CreateAuthedClient();
                Assert.Equal(HttpStatusCode.OK, (await firstClient.GetAsync("/api/health")).StatusCode);
            }

            using var second = new AppFactory(writeSettings: false, rootDir: rootDir);
            using var client = second.CreateClient();
            client.DefaultRequestHeaders.Add(AppFactory.TokenHeader, token);

            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/health")).StatusCode);
            Assert.Equal(token, second.Token);
        }
        finally
        {
            Directory.Delete(rootDir, recursive: true);
        }
    }

    [Fact]
    public void Settings_file_lists_every_setting_after_first_run()
    {
        using var app = new AppFactory(s => s.Remove("Port"));
        _ = app.Server;

        using var doc = JsonDocument.Parse(File.ReadAllText(app.SettingsPath));
        var root = doc.RootElement;
        Assert.Equal(app.DownloadFolder, root.GetProperty("DownloadFolder").GetString());
        Assert.Equal(3, root.GetProperty("MaxDownloads").GetInt32());
        Assert.Equal(5179, root.GetProperty("Port").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("Token").GetString()));
        Assert.Equal(YtDlpFake.ExecutablePath, root.GetProperty("YtDlpPath").GetString());
        Assert.True(root.TryGetProperty("FfmpegPath", out _));
        Assert.True(Directory.Exists(app.DownloadFolder));
    }
}
