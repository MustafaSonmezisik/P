using Microsoft.AspNetCore.Mvc;
using PostOra.Core.Interfaces;

namespace PostOra.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class LogsController : ControllerBase
{
    private readonly IErrorLogService _errorLogService;
    private readonly ILogger<LogsController> _logger;

    public LogsController(IErrorLogService errorLogService, ILogger<LogsController> logger)
    {
        _errorLogService = errorLogService;
        _logger = logger;
    }

    /// <summary>
    /// Job'a ait hata loglarını getirir
    /// </summary>
    [HttpGet("{jobId}")]
    public async Task<IActionResult> GetLogs(Guid jobId, [FromQuery] int limit = 100)
    {
        try
        {
            var logs = await _errorLogService.GetLogsAsync(jobId, limit);
            return Ok(new { success = true, logs, count = logs.Count });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get logs for job {JobId}", jobId);
            return Ok(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Log dosyasının yolunu döner
    /// </summary>
    [HttpGet("{jobId}/path")]
    public IActionResult GetLogPath(Guid jobId)
    {
        var path = _errorLogService.GetLogFilePath(jobId);
        return Ok(new { success = true, path, exists = System.IO.File.Exists(path) });
    }

    /// <summary>
    /// Tüm log dosyalarını listeler
    /// </summary>
    [HttpGet("files")]
    public IActionResult GetLogFiles()
    {
        try
        {
            var logDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
            
            if (!Directory.Exists(logDirectory))
            {
                return Ok(new { success = true, files = Array.Empty<object>() });
            }

            var files = Directory.GetFiles(logDirectory, "*.log")
                .Concat(Directory.GetFiles(logDirectory, "*.json"))
                .Select(f => new
                {
                    name = Path.GetFileName(f),
                    path = f,
                    size = new FileInfo(f).Length,
                    lastModified = new FileInfo(f).LastWriteTime
                })
                .OrderByDescending(f => f.lastModified)
                .ToList();

            return Ok(new { success = true, files, directory = logDirectory });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Belirli bir log dosyasının içeriğini döner
    /// </summary>
    [HttpGet("file/{fileName}")]
    public async Task<IActionResult> GetLogFileContent(string fileName, [FromQuery] int lines = 500)
    {
        try
        {
            var logDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
            var filePath = Path.Combine(logDirectory, fileName);

            if (!System.IO.File.Exists(filePath))
            {
                return NotFound(new { success = false, error = "Log file not found" });
            }

            var allLines = await System.IO.File.ReadAllLinesAsync(filePath);
            var lastLines = allLines.TakeLast(lines).ToArray();

            return Ok(new { 
                success = true, 
                content = lastLines, 
                totalLines = allLines.Length,
                shownLines = lastLines.Length 
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, error = ex.Message });
        }
    }
}

