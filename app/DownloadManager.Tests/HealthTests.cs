using System.Net;
using DownloadManager.Tests.Support;

namespace DownloadManager.Tests;

public class HealthTests
{
    [Fact]
    public async Task Health_with_correct_token_is_ok()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Health_without_token_is_401()
    {
        using var app = new AppFactory();
        using var client = app.CreateClient();

        var response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Health_with_wrong_token_is_401()
    {
        using var app = new AppFactory();
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Add(AppFactory.TokenHeader, "not-the-token");

        var response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
