using Microsoft.AspNetCore.SignalR;
using PostOra.Core.Entities;
using PostOra.Core.Interfaces;

namespace PostOra.Infrastructure.Services;

/// <summary>
/// SignalR üzerinden gerçek zamanlı ilerleme raporlama
/// </summary>
public class SignalRProgressReporter : IMigrationProgressReporter
{
    private readonly IHubContext<MigrationHub, IMigrationHubClient> _hubContext;

    public SignalRProgressReporter(IHubContext<MigrationHub, IMigrationHubClient> hubContext)
    {
        _hubContext = hubContext;
    }

    public async Task ReportProgressAsync(MigrationJob job, CancellationToken cancellationToken = default)
    {
        var progress = new MigrationProgressDto
        {
            JobId = job.Id,
            Status = job.Status.ToString(),
            TotalRows = job.TotalRows,
            ProcessedRows = job.ProcessedRows,
            FailedRows = job.FailedRows,
            TotalTables = job.TotalTables,
            CompletedTables = job.CompletedTables,
            ProgressPercentage = job.ProgressPercentage,
            RowsPerSecond = job.EstimatedRowsPerSecond,
            ElapsedTime = job.ElapsedTime?.ToString(@"hh\:mm\:ss") ?? "00:00:00"
        };

        await _hubContext.Clients.Group(job.Id.ToString())
            .ReceiveProgress(progress);
    }

    public async Task ReportTableProgressAsync(Guid jobId, TableMigrationInfo table, CancellationToken cancellationToken = default)
    {
        var progress = new TableProgressDto
        {
            JobId = jobId,
            SchemaName = table.SchemaName,
            TableName = table.TableName,
            Status = table.Status.ToString(),
            RowCount = table.RowCount,
            ProcessedRows = table.ProcessedRows,
            FailedRows = table.FailedRows,
            ProgressPercentage = table.ProgressPercentage,
            ErrorMessage = table.ErrorMessage
        };

        await _hubContext.Clients.Group(jobId.ToString())
            .ReceiveTableProgress(progress);
    }

    public async Task ReportErrorAsync(Guid jobId, string tableName, string error, CancellationToken cancellationToken = default)
    {
        var errorDto = new MigrationErrorDto
        {
            JobId = jobId,
            TableName = tableName,
            Error = error,
            Timestamp = DateTime.UtcNow
        };

        await _hubContext.Clients.Group(jobId.ToString())
            .ReceiveError(errorDto);
    }
}

/// <summary>
/// SignalR Hub for migration progress
/// </summary>
public class MigrationHub : Hub<IMigrationHubClient>
{
    public async Task JoinJob(string jobId)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, jobId);
    }

    public async Task LeaveJob(string jobId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, jobId);
    }
}

/// <summary>
/// SignalR client interface
/// </summary>
public interface IMigrationHubClient
{
    Task ReceiveProgress(MigrationProgressDto progress);
    Task ReceiveTableProgress(TableProgressDto progress);
    Task ReceiveError(MigrationErrorDto error);
}

/// <summary>
/// Migration progress DTO
/// </summary>
public class MigrationProgressDto
{
    public Guid JobId { get; set; }
    public string Status { get; set; } = string.Empty;
    public long TotalRows { get; set; }
    public long ProcessedRows { get; set; }
    public long FailedRows { get; set; }
    public int TotalTables { get; set; }
    public int CompletedTables { get; set; }
    public double ProgressPercentage { get; set; }
    public long RowsPerSecond { get; set; }
    public string ElapsedTime { get; set; } = string.Empty;
}

/// <summary>
/// Table progress DTO
/// </summary>
public class TableProgressDto
{
    public Guid JobId { get; set; }
    public string SchemaName { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public long RowCount { get; set; }
    public long ProcessedRows { get; set; }
    public long FailedRows { get; set; }
    public double ProgressPercentage { get; set; }
    public string? ErrorMessage { get; set; }
}

/// <summary>
/// Migration error DTO
/// </summary>
public class MigrationErrorDto
{
    public Guid JobId { get; set; }
    public string TableName { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
}

