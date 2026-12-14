using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DownloadManager.Tests.Support;

namespace DownloadManager.Tests;

/// <summary>The theme (dark-theme): one setting in the App for its page and, through the API, the Extension.</summary>
public class ThemeTests
{
    const string Index = """<html lang="en" data-theme="__DM_THEME__"><head><meta name="dm-token" content="__DM_TOKEN__"></head><body>list</body></html>""";

    static AppFactory AppWithBuiltPage(Action<JsonObject>? editSettings = null)
    {
        var app = new AppFactory(editSettings);
        Directory.CreateDirectory(Path.Combine(app.WebPageDir, "assets"));
        File.WriteAllText(Path.Combine(app.WebPageDir, "index.html"), Index);
        return app;
    }

    static async Task<string?> Theme(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonObject>("/api/settings"))!["theme"]?.GetValue<string>();

    static string SavedTheme(AppFactory app)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(app.SettingsPath));
        return doc.RootElement.GetProperty("Theme").GetString()!;
    }

    [Fact]
    public async Task Theme_follows_the_system_until_chosen()
    {
        using var app = AppWithBuiltPage();
        using var client = app.CreateAuthedClient();

        Assert.Equal("system", await Theme(client));
        Assert.Equal("system", SavedTheme(app));
        Assert.Contains("data-theme=\"system\"", await client.GetStringAsync("/"));
    }

    [Theory]
    [InlineData("dark", "dark")]
    [InlineData("Light", "light")]
    [InlineData("system", "system")]
    public async Task Chosen_theme_is_saved_and_given_to_the_page_and_the_panel(string sent, string expected)
    {
        using var app = AppWithBuiltPage();
        using var client = app.CreateAuthedClient();

        var response = await client.PutAsJsonAsync("/api/settings", new { theme = sent });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, (await response.Content.ReadFromJsonAsync<JsonObject>())!["theme"]!.GetValue<string>());
        Assert.Equal(expected, await Theme(client));
        Assert.Equal(expected, SavedTheme(app));
        Assert.Contains($"data-theme=\"{expected}\"", await client.GetStringAsync("/"));
        Assert.Contains($"data-theme=\"{expected}\"", await client.GetStringAsync("/panel"));
    }

    [Fact]
    public async Task Other_settings_leave_the_theme_alone()
    {
        using var app = AppWithBuiltPage(s => s["Theme"] = "dark");
        using var client = app.CreateAuthedClient();

        var response = await client.PutAsJsonAsync("/api/settings", new { fileConnections = 4 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("dark", await Theme(client));
    }

    [Theory]
    [InlineData("purple")]
    [InlineData("")]
    public async Task Unknown_theme_is_400_and_nothing_changes(string sent)
    {
        using var app = AppWithBuiltPage(s => s["Theme"] = "light");
        using var client = app.CreateAuthedClient();

        var response = await client.PutAsJsonAsync("/api/settings", new { theme = sent, fileConnections = 2 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("light", await Theme(client));
        Assert.NotEqual(2, (await client.GetFromJsonAsync<JsonObject>("/api/settings"))!["fileConnections"]!.GetValue<int>());
    }

    // A hand-edited settings file: a known name in any case is kept, anything else (or none) follows the system.
    [Theory]
    [InlineData("DARK", "dark")]
    [InlineData("<script>", "system")]
    [InlineData(null, "system")]
    public void Theme_in_the_settings_file_is_cleaned_on_start(string? written, string expected)
    {
        using var app = AppWithBuiltPage(s => s["Theme"] = written);
        _ = app.Server;

        Assert.Equal(expected, SavedTheme(app));
    }
}
