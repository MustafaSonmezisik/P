using System.Text.Json;
using Microsoft.Extensions.Logging;
using PostOra.Core.Interfaces;

namespace PostOra.Infrastructure.Services;

/// <summary>
/// Hataları dosyaya loglayan servis
/// </summary>
public class ErrorLogService : IErrorLogService
{
    private readonly string _logDirectory;
    private readonly ILogger<ErrorLogService> _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public ErrorLogService(ILogger<ErrorLogService> logger)
    {
        _logger = logger;
        
        // Log klasörü: uygulama dizini/logs
        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        _logDirectory = Path.Combine(baseDir, "logs");
        
        if (!Directory.Exists(_logDirectory))
        {
            Directory.CreateDirectory(_logDirectory);
            _logger.LogInformation("Log directory created: {Path}", _logDirectory);
        }
    }

    public string GetLogFilePath(Guid jobId)
    {
        var date = DateTime.Now.ToString("yyyy-MM-dd");
        return Path.Combine(_logDirectory, $"migration_{jobId}_{date}.json");
    }

    public async Task LogErrorAsync(Guid jobId, string tableName, string error, string? stackTrace = null, Dictionary<string, object?>? context = null)
    {
        var entry = new ErrorLogEntry
        {
            Timestamp = DateTime.UtcNow,
            Level = "ERROR",
            JobId = jobId,
            TableName = tableName,
            Message = error,
            StackTrace = stackTrace,
            Context = context ?? new Dictionary<string, object?>()
        };

        await WriteLogEntryAsync(jobId, entry);
        
        // Console'a da yaz
        _logger.LogError("❌ [{Table}] {Error}", tableName, error);
    }

    public async Task LogWarningAsync(Guid jobId, string tableName, string warning, Dictionary<string, object?>? context = null)
    {
        var entry = new ErrorLogEntry
        {
            Timestamp = DateTime.UtcNow,
            Level = "WARNING",
            JobId = jobId,
            TableName = tableName,
            Message = warning,
            Context = context ?? new Dictionary<string, object?>()
        };

        await WriteLogEntryAsync(jobId, entry);
        _logger.LogWarning("⚠️ [{Table}] {Warning}", tableName, warning);
    }

    public async Task LogInfoAsync(Guid jobId, string message, Dictionary<string, object?>? context = null)
    {
        var entry = new ErrorLogEntry
        {
            Timestamp = DateTime.UtcNow,
            Level = "INFO",
            JobId = jobId,
            TableName = "-",
            Message = message,
            Context = context ?? new Dictionary<string, object?>()
        };

        await WriteLogEntryAsync(jobId, entry);
    }

    private async Task WriteLogEntryAsync(Guid jobId, ErrorLogEntry entry)
    {
        try
        {
            await _writeLock.WaitAsync();
            
            var filePath = GetLogFilePath(jobId);
            
            // JSON Lines formatında yaz (her satır bir JSON)
            var json = JsonSerializer.Serialize(entry, new JsonSerializerOptions 
            { 
                WriteIndented = false,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });
            
            await File.AppendAllTextAsync(filePath, json + Environment.NewLine);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to write log entry to file");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<List<ErrorLogEntry>> GetLogsAsync(Guid jobId, int limit = 100)
    {
        var logs = new List<ErrorLogEntry>();
        var filePath = GetLogFilePath(jobId);
        
        if (!File.Exists(filePath))
            return logs;

        try
        {
            var lines = await File.ReadAllLinesAsync(filePath);
            
            foreach (var line in lines.TakeLast(limit))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                
                try
                {
                    var entry = JsonSerializer.Deserialize<ErrorLogEntry>(line, new JsonSerializerOptions
                    {
                        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                    });
                    
                    if (entry != null)
                        logs.Add(entry);
                }
                catch { /* Skip invalid lines */ }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read log file");
        }

        return logs;
    }
}

