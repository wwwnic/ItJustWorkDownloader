using DownloadManager.App.Engine;
using DownloadManager.Tests.Support;

namespace DownloadManager.Tests;

public class ToolDiagnosticsTests
{
    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    public void Terminal_item_error_survives_rate_limit_warnings(int status)
    {
        var diagnostics = new ToolDiagnostics(new TestClock());
        diagnostics.Add("WARNING: HTTP/1.1 429 Too Many Requests");
        Assert.True(diagnostics.Restricted);
        Assert.True(diagnostics.Undated429);
        diagnostics.Add("  Retry-After: 30");
        Assert.False(diagnostics.Undated429);
        diagnostics.Add($"ERROR: [download] HTTP Error {status}");
        diagnostics.Add("WARNING: HTTP status code: 502");
        Assert.Equal(status, diagnostics.StatusCode);
        Assert.True(diagnostics.RateLimited);
        Assert.True(diagnostics.Restricted);
    }

    [Theory]
    [InlineData("bad")]
    [InlineData("0")]
    [InlineData("Wed, 21 Oct 2015 07:28:00 GMT")]
    public void Another_response_cannot_date_an_earlier_429(string invalid)
    {
        var clock = new TestClock();
        var diagnostics = new ToolDiagnostics(clock);
        diagnostics.Add($"WARNING: 429 Too Many Requests (Retry-After: {invalid})");
        diagnostics.Add("ERROR: HTTP Error 503");
        diagnostics.Add("Retry-After: 25");
        diagnostics.Add("HTTP Error 429; Retry-After: 5");
        Assert.Equal(429, diagnostics.StatusCode);
        Assert.True(diagnostics.Undated429);
        Assert.Equal(clock.GetUtcNow().AddSeconds(25), diagnostics.Until);
    }

    [Fact]
    public void Each_delay_starts_at_receipt_and_the_latest_deadline_wins()
    {
        var clock = new TestClock();
        var diagnostics = new ToolDiagnostics(clock);
        diagnostics.Add("HTTP Error 503 (Retry-After: 30); HTTP Error 429");
        Assert.True(diagnostics.Undated429);
        Assert.Equal(clock.GetUtcNow().AddSeconds(30), diagnostics.Until);
        clock.Advance(TimeSpan.FromSeconds(20));
        diagnostics.Add("Retry-After: 15");
        diagnostics.Add("ERROR: HTTP Error 500");
        Assert.False(diagnostics.Undated429);
        Assert.Equal(clock.GetUtcNow().AddSeconds(15), diagnostics.Until);
        Assert.Equal(429, diagnostics.StatusCode);
    }

    [Fact]
    public void Only_a_refusal_can_supply_a_delay()
    {
        var clock = new TestClock();
        var diagnostics = new ToolDiagnostics(clock);
        const string url = "https://example.org/file?message=HTTP:429&Retry-After:90";
        diagnostics.Add(url);
        Assert.False(ToolDiagnostics.HasHttpError(url));
        Assert.Null(diagnostics.StatusCode);
        diagnostics.Add("Retry-After: 90");
        diagnostics.Add("WARNING: HTTP Error 403");
        diagnostics.Add("ERROR: No formats");
        diagnostics.Add("Retry-After: 90");
        Assert.False(diagnostics.Restricted);
        var date = DateTimeOffset.FromUnixTimeSeconds(clock.GetUtcNow().ToUnixTimeSeconds() + 60);
        diagnostics.Add($"ERROR: HTTP Error 503; Retry-After: {date:R}");
        Assert.Equal(503, diagnostics.StatusCode);
        Assert.True(diagnostics.Restricted);
        Assert.Equal(date, diagnostics.Until);
    }

    [Fact]
    public void Explicit_stop_survives_later_output()
    {
        var diagnostics = new ToolDiagnostics(new TestClock());
        diagnostics.Add("Please stop making requests");
        diagnostics.Add("ERROR: connection reset");
        Assert.True(diagnostics.Stop);
        Assert.True(diagnostics.Restricted);
        Assert.Null(diagnostics.StatusCode);
    }
}
