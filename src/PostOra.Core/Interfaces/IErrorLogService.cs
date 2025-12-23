namespace PostOra.Core.Interfaces;

/// <summary>
/// Hataları dosyaya loglayan servis interface'i
/// </summary>
public interface IErrorLogService
{
    /// <summary>
    /// Hata loglar
    /// </summary>
    Task LogErrorAsync(Guid jobId, string tableName, string error, string? stackTrace = null, Dictionary<string, object?>? context = null);
    
    /// <summary>
    /// Uyarı loglar
    /// </summary>
    Task LogWarningAsync(Guid jobId, string tableName, string warning, Dictionary<string, object?>? context = null);
    
    /// <summary>
    /// Bilgi loglar
    /// </summary>
    Task LogInfoAsync(Guid jobId, string message, Dictionary<string, object?>? context = null);
    
    /// <summary>
    /// Job'a ait logları getirir
    /// </summary>
    Task<List<ErrorLogEntry>> GetLogsAsync(Guid jobId, int limit = 100);
    
    /// <summary>
    /// Log dosyasının yolunu döner
    /// </summary>
    string GetLogFilePath(Guid jobId);
}

/// <summary>
/// Log entry modeli
/// </summary>
public class ErrorLogEntry
{
    public DateTime Timestamp { get; set; }
    public string Level { get; set; } = "INFO";
    public Guid JobId { get; set; }
    public string TableName { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? StackTrace { get; set; }
    public Dictionary<string, object?> Context { get; set; } = new();
}

