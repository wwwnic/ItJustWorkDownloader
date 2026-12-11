using System.Net;
using DownloadManager.Tests.Support;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace DownloadManager.Tests;

public class BindingTests
{
    [Fact]
    public async Task Listens_on_127_0_0_1_only()
    {
        using var app = new AppFactory();
        app.UseKestrel();
        app.StartServer();

        var addresses = app.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses;

        Assert.NotEmpty(addresses);
        Assert.All(addresses, a => Assert.StartsWith("http://127.0.0.1:", a));

        // And it really answers over a socket.
        using var http = new HttpClient { BaseAddress = new Uri(addresses.First()) };
        http.DefaultRequestHeaders.Add(AppFactory.TokenHeader, app.Token);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/health")).StatusCode);
    }
}
