using System.Net;
using DownloadManager.Tests.Support;

namespace DownloadManager.Tests;

public class CorsTests
{
    const string ExtensionOrigin = "chrome-extension://abcdefghijklmnopabcdefghijklmnop";

    [Fact]
    public async Task Preflight_from_extension_is_allowed_without_token()
    {
        using var app = new AppFactory();
        using var client = app.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/health");
        request.Headers.Add("Origin", ExtensionOrigin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "x-token,content-type");

        var response = await client.SendAsync(request);

        Assert.True(response.IsSuccessStatusCode, $"preflight returned {(int)response.StatusCode}");
        Assert.Equal(ExtensionOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        var allowed = string.Join(",", response.Headers.GetValues("Access-Control-Allow-Headers")).ToLowerInvariant();
        Assert.Contains("x-token", allowed);
    }

    [Fact]
    public async Task Extension_request_gets_cors_header()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add("Origin", ExtensionOrigin);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ExtensionOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    [Fact]
    public async Task Wrong_token_401_still_readable_by_extension()
    {
        using var app = new AppFactory();
        using var client = app.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add("Origin", ExtensionOrigin);
        request.Headers.Add(AppFactory.TokenHeader, "wrong");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ExtensionOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    [Theory]
    [InlineData("http://127.0.0.1:5391", true)]
    [InlineData("http://localhost:5391", true)]
    [InlineData("http://localhost:3000", false)]
    [InlineData("http://127.0.0.1:8080", false)]
    [InlineData("http://localhost", false)]
    public async Task Localhost_origin_is_allowed_only_on_the_apps_own_port(string origin, bool allowed)
    {
        using var app = new AppFactory(s => s["Port"] = 5391);
        using var client = app.CreateAuthedClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add("Origin", origin);

        var response = await client.SendAsync(request);

        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Random_website_gets_no_cors_header()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add("Origin", "https://evil.example");

        var response = await client.SendAsync(request);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }
}
