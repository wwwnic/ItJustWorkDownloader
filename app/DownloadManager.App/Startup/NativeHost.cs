using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Startup;

/// <summary>
/// Chrome native messaging framing: a 4-byte little-endian length, then that many bytes of UTF-8 JSON.
/// </summary>
public static class NativeMessaging
{
    /// <summary>Longest message accepted from Chrome (ours are tiny).</summary>
    public const int MaxMessageBytes = 64 * 1024;

    /// <summary>The next message, or null when Chrome closed stdin first. Throws on a bad or too long message.</summary>
    public static async Task<JsonNode?> ReadAsync(Stream input, CancellationToken ct = default)
    {
        var header = new byte[4];
        if (!await ReadExactlyOrEndAsync(input, header, ct)) return null;
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 0 || length > MaxMessageBytes)
            throw new InvalidDataException($"message of {length} bytes refused (at most {MaxMessageBytes})");
        var body = new byte[length];
        if (!await ReadExactlyOrEndAsync(input, body, ct)) throw new EndOfStreamException("message cut short");
        return JsonNode.Parse(body);
    }

    public static async Task WriteAsync(Stream output, object message, CancellationToken ct = default)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await output.WriteAsync(header, ct);
        await output.WriteAsync(body, ct);
        await output.FlushAsync(ct);
    }

    /// <summary>False if the stream ended before the first byte; throws if it ends part way.</summary>
    static async Task<bool> ReadExactlyOrEndAsync(Stream input, byte[] buffer, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await input.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0)
            {
                if (read == 0) return false;
                throw new EndOfStreamException("message cut short");
            }
            read += n;
        }
        return true;
    }
}

/// <summary>
/// Native Host: what the App's exe does when Chrome starts it for the Extension (first argument
/// <c>chrome-extension://…</c>, the caller's origin, set by Chrome). <c>start</c>: starts the App in the background
/// if it isn't answering, waits until it answers, replies. <c>pair</c>: gives an allowed Extension the token and
/// port from the settings file (Pairing), without starting the App. Nothing but framed replies may reach stdout:
/// Chrome reads it. The token is never written anywhere else.
/// </summary>
public sealed class NativeHost(
    int port,
    string startErrorPath,
    Func<CancellationToken, Task<bool>> isRunning,
    Action launch,
    TimeSpan? startTimeout = null,
    TimeSpan? pollEvery = null,
    Func<bool>? isLocked = null,
    string? callerId = null,
    Func<PairingInfo?>? readPairing = null)
{
    /// <summary>The name Chrome knows the Native Host by (registration and the Extension).</summary>
    public const string Name = "com.itjustwork.downloadmanager";

    /// <summary>Written next to the settings file when the App stops during startup; read by the Native Host.</summary>
    public const string StartErrorFileName = "start-error.txt";

    readonly TimeSpan timeout = startTimeout ?? TimeSpan.FromSeconds(30);
    readonly TimeSpan poll = pollEvery ?? TimeSpan.FromMilliseconds(250);
    /// <summary>After a start error shows, how long the App still gets to answer (another start may have won).</summary>
    static readonly TimeSpan ErrorGrace = TimeSpan.FromSeconds(2);

    public static bool IsChromeLaunch(string[] args) =>
        args.Length > 0 && args[0].StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Answer to one message from the Extension.</summary>
    public async Task<object> HandleAsync(JsonNode? message, CancellationToken ct = default)
    {
        var type = message?["type"]?.GetValueKind() == JsonValueKind.String ? message["type"]!.GetValue<string>() : null;
        if (type == "pair") return Pair();
        if (type != "start")
            return new { status = "failed", message = $"Unknown request '{type}'.", port };

        if (await isRunning(ct)) return new { status = "running", port };

        // An App holds the lock but doesn't answer yet (still starting, or busy): wait for it rather than
        // start a second one. Launch only if it stops meanwhile.
        var launched = false;
        var deadline = DateTime.UtcNow + timeout;
        DateTime? errorSeen = null;
        while (DateTime.UtcNow < deadline)
        {
            if (!launched && !IsLocked())
            {
                try { File.Delete(startErrorPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                try { launch(); }
                catch (Exception e)
                {
                    return new { status = "failed", message = $"Could not start the App: {e.Message}", port };
                }
                launched = true;
            }
            if (await isRunning(ct)) return new { status = "started", port };
            if (launched)
            {
                if (errorSeen is null && File.Exists(startErrorPath)) errorSeen = DateTime.UtcNow;
                if (errorSeen is { } seen && DateTime.UtcNow - seen >= ErrorGrace)
                    return new { status = "failed", message = ReadStartError(), port };
            }
            await Task.Delay(poll, ct);
        }
        // Started (by us or before) but never answered: most likely stuck. Say how to get out of it.
        return new { status = "failed", stuck = true, message = NotRespondingText(timeout), port };
    }

    public const string NotRunYetText = "The App hasn't run yet. Start it once, then try again.";
    public const string NotAllowedText = "This Extension can't pair automatically. Paste the token from the App's page (Settings) in its settings.";

    /// <summary>
    /// Pairing: the token and port, only for an Extension Chrome may let in (our built-in id, or one that already
    /// paired with the token). Chrome already refuses any other caller; this is the second check.
    /// </summary>
    object Pair()
    {
        // No caller id (not started by Chrome for an Extension): refused before the settings file is even read.
        if (callerId is null) return new { status = "failed", message = NotAllowedText };
        PairingInfo? info;
        try { info = readPairing?.Invoke(); }
        catch (Exception) { info = null; }
        if (info is null || string.IsNullOrWhiteSpace(info.Token))
            return new { status = "failed", message = NotRunYetText };
        if (!ChromeRegistration.AllowedIds(info.Extensions).Contains(callerId))
            return new { status = "failed", message = NotAllowedText };
        return new { status = "paired", token = info.Token, port = info.Port };
    }

    /// <summary>What to tell the user when the App holds on but never answers: end it, then try again.</summary>
    public static string NotRespondingText(TimeSpan waited) =>
        $"The App is not responding (no answer in {waited.TotalSeconds:0} seconds). " +
        (OperatingSystem.IsWindows()
            ? "End \"DownloadManager.App.exe\" in Task Manager (Details tab), then try again."
            : "End the DownloadManager.App process (pkill -f DownloadManager.App), then try again.");

    bool IsLocked()
    {
        try { return isLocked?.Invoke() ?? false; }
        catch (Exception) { return false; }
    }

    string ReadStartError()
    {
        try
        {
            var text = File.ReadAllText(startErrorPath).Trim();
            return text.Length > 0 ? text : "The App stopped while starting.";
        }
        catch (IOException) { return "The App stopped while starting."; }
    }

    /// <summary>Entry point in Native Host mode (see <see cref="IsChromeLaunch"/>). Returns the exit code.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();
        try
        {
            var settingsPath = SettingsFilePath();
            var port = ReadPort(settingsPath);
            var host = new NativeHost(port, Path.Combine(Path.GetDirectoryName(settingsPath)!, StartErrorFileName),
                ct => AnswersAsync(port, ct), AppLauncher.StartDetached,
                isLocked: () => InstanceLock.IsHeld(InstanceLock.PathFor(settingsPath)),
                callerId: ChromeRegistration.ExtensionId(args.FirstOrDefault()),
                readPairing: () => ReadPairing(settingsPath));
            // Chrome sends one message per sendNativeMessage(); answer each until it closes stdin.
            while (await NativeMessaging.ReadAsync(stdin) is { } message)
                await NativeMessaging.WriteAsync(stdout, await host.HandleAsync(message));
            return 0;
        }
        catch (Exception e)
        {
            try { await NativeMessaging.WriteAsync(stdout, new { status = "failed", message = e.Message }); } catch { /* Chrome left */ }
            return 1;
        }
    }

    /// <summary>The settings file the App would use: <c>SettingsPath</c> from the environment, else the default.</summary>
    public static string SettingsFilePath()
    {
        var fromEnv = Environment.GetEnvironmentVariable(SettingsStore.PathKey);
        return Path.GetFullPath(string.IsNullOrWhiteSpace(fromEnv) ? SettingsStore.DefaultFilePath() : fromEnv);
    }

    /// <summary>Port from the settings file, without creating or changing it (the App does that).</summary>
    public static int ReadPort(string settingsPath)
    {
        try
        {
            if (File.Exists(settingsPath) &&
                JsonNode.Parse(File.ReadAllText(settingsPath)) is JsonObject o &&
                o.FirstOrDefault(kv => string.Equals(kv.Key, nameof(AppSettings.Port), StringComparison.OrdinalIgnoreCase)).Value is JsonValue v &&
                v.TryGetValue<int>(out var p) && p > 0)
                return p;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return AppSettings.DefaultPort;
    }

    /// <summary>
    /// Token, port and paired Extension ids from the settings file, without creating or changing it; null when
    /// there is no settings file yet (the App never ran).
    /// </summary>
    public static PairingInfo? ReadPairing(string settingsPath)
    {
        if (!File.Exists(settingsPath)) return null;
        if (JsonNode.Parse(File.ReadAllText(settingsPath)) is not JsonObject o) return null;
        JsonNode? Get(string name) =>
            o.FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
        var token = Get(nameof(AppSettings.Token)) is JsonValue t && t.TryGetValue<string>(out var s) ? s.Trim() : "";
        var ids = Get(nameof(AppSettings.ChromeExtensions)) is JsonArray a
            ? a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var id) ? id : null).OfType<string>().ToList()
            : [];
        return new PairingInfo(token, ReadPort(settingsPath), ids);
    }

    /// <summary>Is something answering HTTP on the App's port? Any status counts (no token needed).</summary>
    public static async Task<bool> AnswersAsync(int port, CancellationToken ct)
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(1) };
        try
        {
            using var _ = await http.GetAsync($"http://127.0.0.1:{port}/api/health", ct);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    /// <summary>Writes why the App stopped at startup next to the settings file, for the Native Host. Never throws.</summary>
    public static void WriteStartError(string? settingsPath, string message)
    {
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath ?? SettingsFilePath()))!, StartErrorFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, message, new UTF8Encoding(false));
        }
        catch { /* best effort */ }
    }
}

/// <summary>What the Native Host needs from the settings file to pair an Extension.</summary>
public sealed record PairingInfo(string Token, int Port, IReadOnlyList<string> Extensions);
