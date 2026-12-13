using System.Text;

namespace DownloadManager.App.Logging;

/// <summary>
/// Writes the App's log to <c>logs/app.log</c> next to the settings file: with no console window on Windows,
/// it is where the App's messages go (the Tray Icon's "Open log" opens it). At <see cref="MaxBytes"/> the file
/// becomes <c>app.1.log</c> (replacing the older one) and a new one starts. A write that fails is dropped.
/// Filtered by the "Logging" configuration like the console (alias "File").
/// </summary>
[ProviderAlias("File")]
public sealed class FileLoggerProvider(string filePath, long maxBytes = FileLoggerProvider.MaxBytes) : ILoggerProvider
{
    public const long MaxBytes = 1024 * 1024;
    public const string FolderName = "logs";
    public const string FileName = "app.log";
    public const string OldFileName = "app.1.log";

    static readonly Lock Gate = new(); // one lock for every provider on the same machine-wide file in this process

    public string FilePath { get; } = Path.GetFullPath(filePath);

    /// <summary>The log file for a settings file (null or empty: the default settings file).</summary>
    public static string PathFor(string? settingsPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(
            string.IsNullOrWhiteSpace(settingsPath) ? Settings.SettingsStore.DefaultFilePath() : settingsPath))!, FolderName, FileName);

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, ShortCategory(categoryName));

    /// <summary>The last part of a category (DownloadManager.App.Startup.ChromeRegistration → ChromeRegistration).</summary>
    public static string ShortCategory(string category) =>
        category.LastIndexOf('.') is var i and >= 0 && i < category.Length - 1 ? category[(i + 1)..] : category;

    /// <summary>One line in the log: time, level, category, message, then the exception if any.</summary>
    public static string Line(DateTimeOffset at, LogLevel level, string category, string message, Exception? exception)
    {
        var line = new StringBuilder()
            .Append(at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ')
            .Append(LevelText(level)).Append(' ')
            .Append(category).Append(": ").Append(message);
        if (exception is not null) line.Append(Environment.NewLine).Append(exception);
        return line.Append(Environment.NewLine).ToString();
    }

    static string LevelText(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Information => "INFO ",
        LogLevel.Warning => "WARN ",
        LogLevel.Error => "ERROR",
        LogLevel.Critical => "CRIT ",
        _ => "     ",
    };

    /// <summary>Appends a line, rolling the file over first when it would pass the size limit. Never throws.</summary>
    public void Write(string line)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var bytes = Encoding.UTF8.GetByteCount(line);
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > 0 && file.Length + bytes > maxBytes)
                    File.Move(FilePath, Path.Combine(file.DirectoryName!, OldFileName), overwrite: true);
                File.AppendAllText(FilePath, line, new UTF8Encoding(false));
            }
            catch (Exception) { /* the log must never stop the App */ }
        }
    }

    /// <summary>Writes one line straight to the log of a settings file (when the App stops before or after its host runs).</summary>
    public static void WriteNow(string? settingsPath, LogLevel level, string category, string message, Exception? exception = null)
    {
        try { new FileLoggerProvider(PathFor(settingsPath)).Write(Line(DateTimeOffset.Now, level, category, message, exception)); }
        catch (Exception) { /* best effort */ }
    }

    public void Dispose() { }

    sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            provider.Write(Line(DateTimeOffset.Now, logLevel, category, formatter(state, exception), exception));
        }
    }
}
