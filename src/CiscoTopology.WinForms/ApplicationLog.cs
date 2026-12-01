using System.Reflection;
using Microsoft.Extensions.Logging;

namespace CiscoTopology.WinForms;

public static class ApplicationLog
{
    private static readonly object Sync = new();
    public static string LogDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CiscoTopology", "Logs");

    public static string CurrentLogPath => Path.Combine(LogDirectory, $"cisco-network-scanner-{DateTime.Now:yyyy-MM-dd}.log");

    public static void Initialize()
    {
        Directory.CreateDirectory(LogDirectory);
        CleanupOldLogs();
        Write("INFO", "Application", $"Application starting. Version={GetVersion()}; OS={Environment.OSVersion}; " +
            $"Process64Bit={Environment.Is64BitProcess}; Language={SafeLanguageCode()}");
    }

    public static void Write(string level, string category, string message, Exception? exception = null)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            var line = $"{DateTimeOffset.Now:O} [{level}] [Thread:{Environment.CurrentManagedThreadId}] [{category}] {message}";
            if (exception is not null) line += Environment.NewLine + exception;
            lock (Sync) File.AppendAllText(CurrentLogPath, line + Environment.NewLine);
        }
        catch { }
    }

    private static string GetVersion() =>
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";

    private static string SafeLanguageCode()
    {
        try { return LocalizationManager.Current?.Code ?? "not-initialized"; }
        catch { return "not-initialized"; }
    }

    private static void CleanupOldLogs()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(LogDirectory, "*.log")
                         .Select(x => new FileInfo(x)).OrderByDescending(x => x.LastWriteTimeUtc).Skip(30))
                file.Delete();
        }
        catch { }
    }
}

public sealed class FileLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new FileLogger(categoryName);
    public void Dispose() { }

    private sealed class FileLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            ApplicationLog.Write(logLevel.ToString().ToUpperInvariant(), category, formatter(state, exception), exception);
        }
    }
}
