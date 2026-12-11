using System.Net;
using DownloadManager.Tests.Support;

namespace DownloadManager.Tests;

/// <summary>The App serves the built web page; its index.html carries the token for the page's API calls.</summary>
public class WebPageTests
{
    const string Index = """<html><head><meta name="dm-token" content="__DM_TOKEN__"></head><body>list</body></html>""";

    static AppFactory AppWithBuiltPage()
    {
        var app = new AppFactory();
        Directory.CreateDirectory(Path.Combine(app.WebPageDir, "assets"));
        File.WriteAllText(Path.Combine(app.WebPageDir, "index.html"), Index);
        File.WriteAllText(Path.Combine(app.WebPageDir, "assets", "app.js"), "console.log('hi')");
        return app;
    }

    [Fact]
    public async Task Root_serves_page_with_token_injected()
    {
        using var app = AppWithBuiltPage();
        using var client = app.CreateClient();

        var response = await client.GetAsync("/");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains($"""<meta name="dm-token" content="{app.Token}">""", html);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
    }

    // DNS rebinding: evil.example resolved to 127.0.0.1 is "same origin" for the browser, but Host gives it away.
    [Fact]
    public async Task Page_requested_under_foreign_host_is_403_without_token()
    {
        using var app = AppWithBuiltPage();
        using var client = app.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Host = "evil.example";

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain(app.Token, await response.Content.ReadAsStringAsync());
    }

    // CORS allows any http://localhost:<port> origin, so a page from another local server must not read the token.
    [Theory]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Sec-Fetch-Site", "same-site")] // other localhost ports count as same-site
    [InlineData("Origin", "http://localhost:3000")]
    [InlineData("Origin", "https://evil.example")]
    public async Task Page_fetched_from_another_site_is_403_without_token(string header, string value)
    {
        using var app = AppWithBuiltPage();
        using var client = app.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add(header, value);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain(app.Token, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("none")]        // typed in the address bar
    [InlineData("same-origin")] // reload / link from the page itself
    public async Task Page_opened_directly_gets_token(string secFetchSite)
    {
        using var app = AppWithBuiltPage();
        using var client = app.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Sec-Fetch-Site", secFetchSite);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(app.Token, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Page_not_built_is_404_with_build_hint()
    {
        using var app = new AppFactory(); // empty web folder
        using var client = app.CreateClient();

        var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("npm run build", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Page_built_after_App_started_is_served()
    {
        using var app = new AppFactory(); // empty web folder at start
        using var client = app.CreateClient();
        await client.GetAsync("/");

        Directory.CreateDirectory(Path.Combine(app.WebPageDir, "assets"));
        File.WriteAllText(Path.Combine(app.WebPageDir, "index.html"), Index);
        File.WriteAllText(Path.Combine(app.WebPageDir, "assets", "app.js"), "console.log('hi')");

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/assets/app.js")).StatusCode);
    }

    [Fact]
    public async Task Built_assets_are_served()
    {
        using var app = AppWithBuiltPage();
        using var client = app.CreateClient();

        var response = await client.GetAsync("/assets/app.js");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("console.log('hi')", await response.Content.ReadAsStringAsync());
    }
}
