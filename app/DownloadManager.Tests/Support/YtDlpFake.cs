using System.Text.Json;
using global::FakeYtDlp;

namespace DownloadManager.Tests.Support;

/// <summary>
/// Test-side handle on the fake yt-dlp (Seam B).
/// Scenarios are keyed by URL, so parallel tests never clash: use a unique URL per test.
/// </summary>
public static class YtDlpFake
{
    public static string ExecutablePath { get; }
    public static string ScenarioDir { get; }

    static YtDlpFake()
    {
        var name = OperatingSystem.IsWindows() ? "FakeYtDlp.exe" : "FakeYtDlp";
        ExecutablePath = Path.Combine(AppContext.BaseDirectory, name);
        if (!File.Exists(ExecutablePath))
            throw new InvalidOperationException(
                $"Fake yt-dlp not found at {ExecutablePath}. Build the test project (it references FakeYtDlp).");
        if (!OperatingSystem.IsWindows())
        {
            // MSBuild copies may drop the execute bit.
            File.SetUnixFileMode(ExecutablePath, File.GetUnixFileMode(ExecutablePath)
                | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }

        // One constant value for the whole test run (inherited by child processes).
        ScenarioDir = Path.Combine(Path.GetTempPath(), "dm-tests", "fake-ytdlp-" + Environment.ProcessId);
        Directory.CreateDirectory(ScenarioDir);
        Environment.SetEnvironmentVariable(ScenarioStore.DirEnvVar, ScenarioDir);
    }

    /// <summary>Script what the fake does when called with <paramref name="url"/>.</summary>
    public static void Register(string url, FakeScenario scenario) =>
        File.WriteAllText(ScenarioStore.ScenarioPath(ScenarioDir, url),
            JsonSerializer.Serialize(scenario, ScenarioStore.Json));

    /// <summary>
    /// Argument lists of every call the fake received for <paramref name="url"/>, in order, except the App asking where
    /// a Format's streams are (<see cref="ResolveCalls"/>).
    /// </summary>
    public static IReadOnlyList<string[]> Calls(string url) => AllCalls(url).Where(a => !IsResolve(a)).ToList();

    /// <summary>Calls asking where a Format's streams are ("-J ... -f FORMAT").</summary>
    public static IReadOnlyList<string[]> ResolveCalls(string url) => AllCalls(url).Where(IsResolve).ToList();

    static bool IsResolve(string[] a) => a.Contains("-J") && a.Contains("-f");

    static IReadOnlyList<string[]> AllCalls(string url)
    {
        var path = ScenarioStore.CallsPath(ScenarioDir, url);
        if (!File.Exists(path)) return [];
        return File.ReadAllLines(path)
            .Where(l => l.Length > 0)
            .Select(l => JsonSerializer.Deserialize<string[]>(l)!)
            .ToList();
    }

    /// <summary>Contents of every --cookies file the fake received for <paramref name="url"/>, appended; "" when none.</summary>
    public static string CookieFiles(string url)
    {
        var path = ScenarioStore.CookiesPath(ScenarioDir, url);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    /// <summary>A URL unique to this call, handy to keep tests isolated.</summary>
    public static string UniqueUrl(string name = "video") =>
        $"https://fake.test/{name}/{Guid.NewGuid():N}";
}
