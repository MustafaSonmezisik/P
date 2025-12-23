using System.Collections.Concurrent;

namespace PostOra.Api;

/// <summary>
/// Dosyaya log yazan provider
/// </summary>
public class FileLoggerProvider : ILoggerProvider
{
    private readonly string _logDirectory;
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new();

    public FileLoggerProvider(string logDirectory)
    {
        _logDirectory = logDirectory;
    }

    public ILogger CreateLogger(string categoryName)
    {
        return _loggers.GetOrAdd(categoryName, name => new FileLogger(_logDirectory, name));
    }

    public void Dispose()
    {
        _loggers.Clear();
    }
}

public class FileLogger : ILogger
{
    private readonly string _logDirectory;
    private readonly string _categoryName;
    private readonly object _lock = new();

    public FileLogger(string logDirectory, string categoryName)
    {
        _logDirectory = logDirectory;
        _categoryName = categoryName;
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;

        try
        {
            var message = formatter(state, exception);
            var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            var level = logLevel.ToString().ToUpper().PadRight(7);
            
            // Sadece önemli kategorileri logla (PostOra namespace)
            var shortCategory = _categoryName.Contains('.') 
                ? _categoryName.Split('.').Last() 
                : _categoryName;
            
            var logLine = $"[{timestamp}] [{level}] [{shortCategory}] {message}";
            
            if (exception != null)
            {
                logLine += Environment.NewLine + $"  Exception: {exception.GetType().Name}: {exception.Message}";
                logLine += Environment.NewLine + $"  StackTrace: {exception.StackTrace}";
            }
            
            logLine += Environment.NewLine;

            // Günlük log dosyası
            var fileName = $"postora_{DateTime.Now:yyyy-MM-dd}.log";
            var filePath = Path.Combine(_logDirectory, fileName);

            lock (_lock)
            {
                File.AppendAllText(filePath, logLine);
            }
        }
        catch
        {
            // Log yazma hatalarını yut - sonsuz döngüye girmesin
        }
    }
}

