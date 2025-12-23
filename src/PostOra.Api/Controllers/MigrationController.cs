using Hangfire;
using Microsoft.AspNetCore.Mvc;
using PostOra.Core.Entities;
using PostOra.Core.Interfaces;

namespace PostOra.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MigrationController : ControllerBase
{
    private readonly IEtlEngine _etlEngine;
    private readonly IMigrationJobStore _jobStore;
    private readonly IBackgroundJobClient _backgroundJobClient;
    private readonly ILogger<MigrationController> _logger;

    public MigrationController(
        IEtlEngine etlEngine,
        IMigrationJobStore jobStore,
        IBackgroundJobClient backgroundJobClient,
        ILogger<MigrationController> logger)
    {
        _etlEngine = etlEngine;
        _jobStore = jobStore;
        _backgroundJobClient = backgroundJobClient;
        _logger = logger;
    }

    /// <summary>
    /// Tüm migration job'larını listeler
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<List<MigrationJobDto>>> GetJobs()
    {
        var jobs = await _jobStore.GetAllAsync();
        return Ok(jobs.Select(MapToDto).ToList());
    }

    /// <summary>
    /// Belirli bir job'ı getirir
    /// </summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<MigrationJobDto>> GetJob(Guid id)
    {
        var job = await _jobStore.GetAsync(id);
        if (job == null)
        {
            return NotFound();
        }
        return Ok(MapToDto(job));
    }

    /// <summary>
    /// Yeni bir migration job oluşturur
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<MigrationJobDto>> CreateJob([FromBody] CreateMigrationJobRequest request)
    {
        var job = new MigrationJob
        {
            Name = request.Name,
            Description = request.Description,
            SourceConnectionString = request.SourceConnectionString,
            TargetConnectionString = request.TargetConnectionString,
            Settings = request.Settings ?? new MigrationSettings()
        };

        job = await _jobStore.CreateAsync(job);
        
        _logger.LogInformation("Created migration job {JobId}: {JobName}", job.Id, job.Name);
        
        return CreatedAtAction(nameof(GetJob), new { id = job.Id }, MapToDto(job));
    }

    /// <summary>
    /// Job'ı siler
    /// </summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteJob(Guid id)
    {
        var job = await _jobStore.GetAsync(id);
        if (job == null)
        {
            return NotFound();
        }

        if (job.Status == MigrationStatus.InProgress)
        {
            return BadRequest("Cannot delete a running job. Please cancel it first.");
        }

        await _jobStore.DeleteAsync(id);
        return NoContent();
    }

    /// <summary>
    /// Kaynak veritabanını analiz eder
    /// </summary>
    [HttpPost("{id:guid}/analyze")]
    public async Task<ActionResult<MigrationJobDto>> AnalyzeSource(Guid id)
    {
        var job = await _jobStore.GetAsync(id);
        if (job == null)
        {
            return NotFound();
        }

        try
        {
            job = await _etlEngine.AnalyzeSourceAsync(job);
            return Ok(MapToDto(job));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Analysis failed for job {JobId}", id);
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Migration'ı başlatır (background job olarak)
    /// </summary>
    [HttpPost("{id:guid}/start")]
    public async Task<ActionResult<MigrationJobDto>> StartMigration(Guid id)
    {
        var job = await _jobStore.GetAsync(id);
        if (job == null)
        {
            return NotFound();
        }

        if (job.Status == MigrationStatus.InProgress)
        {
            return BadRequest("Job is already running.");
        }

        if (job.Tables.Count == 0)
        {
            return BadRequest("Please analyze the source database first.");
        }

        // Background job olarak başlat - Hangfire DI container'dan servisi çözecek
        var hangfireJobId = _backgroundJobClient.Enqueue<IEtlEngine>(x => x.StartMigrationAsync(id, CancellationToken.None));
        
        _logger.LogInformation("Started migration job {JobId} with Hangfire job {HangfireJobId}", id, hangfireJobId);
        
        job.Status = MigrationStatus.InProgress;
        await _jobStore.UpdateAsync(job);
        
        return Ok(MapToDto(job));
    }

    /// <summary>
    /// Migration'ı duraklatır
    /// </summary>
    [HttpPost("{id:guid}/pause")]
    public async Task<IActionResult> PauseMigration(Guid id)
    {
        var job = await _jobStore.GetAsync(id);
        if (job == null)
        {
            return NotFound();
        }

        await _etlEngine.PauseMigrationAsync(id);
        
        job.Status = MigrationStatus.Paused;
        await _jobStore.UpdateAsync(job);
        
        return Ok(MapToDto(job));
    }

    /// <summary>
    /// Migration'ı devam ettirir (kaldığı yerden)
    /// </summary>
    [HttpPost("{id:guid}/resume")]
    public async Task<IActionResult> ResumeMigration(Guid id)
    {
        var job = await _jobStore.GetAsync(id);
        if (job == null)
        {
            return NotFound();
        }

        // Sadece Paused veya Failed durumundaki job'lar resume edilebilir
        if (job.Status != MigrationStatus.Paused && job.Status != MigrationStatus.Failed)
        {
            return BadRequest($"Job cannot be resumed. Current status: {job.Status}");
        }

        // Pause flag'ini kaldır
        await _etlEngine.ResumeMigrationAsync(id);
        
        // Hangfire ile yeniden başlat - kaldığı yerden devam edecek - Hangfire DI container'dan servisi çözecek
        var hangfireJobId = _backgroundJobClient.Enqueue<IEtlEngine>(x => x.StartMigrationAsync(id, CancellationToken.None));
        
        _logger.LogInformation("Resumed migration job {JobId} with Hangfire job {HangfireJobId}", id, hangfireJobId);
        
        job.Status = MigrationStatus.InProgress;
        await _jobStore.UpdateAsync(job);
        
        return Ok(MapToDto(job));
    }

    /// <summary>
    /// Migration'ı iptal eder
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> CancelMigration(Guid id)
    {
        var job = await _jobStore.GetAsync(id);
        if (job == null)
        {
            return NotFound();
        }

        await _etlEngine.CancelMigrationAsync(id);
        
        job.Status = MigrationStatus.Cancelled;
        await _jobStore.UpdateAsync(job);
        
        return Ok(MapToDto(job));
    }

    /// <summary>
    /// Tek bir tabloyu migrate eder
    /// </summary>
    [HttpPost("{id:guid}/tables/{schema}/{table}/migrate")]
    public async Task<IActionResult> MigrateTable(Guid id, string schema, string table)
    {
        var job = await _jobStore.GetAsync(id);
        if (job == null)
        {
            return NotFound();
        }

        try
        {
            _backgroundJobClient.Enqueue<IEtlEngine>(x => x.MigrateTableAsync(id, schema, table, CancellationToken.None));
            return Accepted();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start table migration for {Schema}.{Table}", schema, table);
            return BadRequest(new { error = ex.Message });
        }
    }

    private static MigrationJobDto MapToDto(MigrationJob job)
    {
        return new MigrationJobDto
        {
            Id = job.Id,
            Name = job.Name,
            Description = job.Description,
            Status = job.Status.ToString(),
            CreatedAt = job.CreatedAt,
            StartedAt = job.StartedAt,
            CompletedAt = job.CompletedAt,
            TotalRows = job.TotalRows,
            ProcessedRows = job.ProcessedRows,
            FailedRows = job.FailedRows,
            TotalTables = job.TotalTables,
            CompletedTables = job.CompletedTables,
            ProgressPercentage = job.ProgressPercentage,
            RowsPerSecond = job.EstimatedRowsPerSecond,
            ElapsedTime = job.ElapsedTime?.ToString(@"hh\:mm\:ss"),
            LastError = job.LastError,
            Tables = job.Tables.Select(t => new TableMigrationInfoDto
            {
                SchemaName = t.SchemaName,
                TableName = t.TableName,
                RowCount = t.RowCount,
                ProcessedRows = t.ProcessedRows,
                FailedRows = t.FailedRows,
                SizeFormatted = t.SizeFormatted,
                Status = t.Status.ToString(),
                ProgressPercentage = t.ProgressPercentage,
                ErrorMessage = t.ErrorMessage
            }).ToList(),
            Settings = job.Settings
        };
    }
}

#region DTOs

public class CreateMigrationJobRequest
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string SourceConnectionString { get; set; } = string.Empty;
    public string TargetConnectionString { get; set; } = string.Empty;
    public MigrationSettings? Settings { get; set; }
}

public class MigrationJobDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public long TotalRows { get; set; }
    public long ProcessedRows { get; set; }
    public long FailedRows { get; set; }
    public int TotalTables { get; set; }
    public int CompletedTables { get; set; }
    public double ProgressPercentage { get; set; }
    public long RowsPerSecond { get; set; }
    public string? ElapsedTime { get; set; }
    public string? LastError { get; set; }
    public List<TableMigrationInfoDto> Tables { get; set; } = new();
    public MigrationSettings Settings { get; set; } = new();
}

public class TableMigrationInfoDto
{
    public string SchemaName { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public long RowCount { get; set; }
    public long ProcessedRows { get; set; }
    public long FailedRows { get; set; }
    public string SizeFormatted { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public double ProgressPercentage { get; set; }
    public string? ErrorMessage { get; set; }
}

#endregion

