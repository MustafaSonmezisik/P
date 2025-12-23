using Microsoft.AspNetCore.Mvc;
using PostOra.Core.Interfaces;

namespace PostOra.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ConnectionController : ControllerBase
{
    private readonly IOracleService _oracleService;
    private readonly IPostgresService _postgresService;
    private readonly ILogger<ConnectionController> _logger;

    public ConnectionController(
        IOracleService oracleService,
        IPostgresService postgresService,
        ILogger<ConnectionController> logger)
    {
        _oracleService = oracleService;
        _postgresService = postgresService;
        _logger = logger;
    }

    /// <summary>
    /// Oracle bağlantısını test eder
    /// </summary>
    [HttpPost("test/oracle")]
    public async Task<ActionResult<ConnectionTestResult>> TestOracleConnection([FromBody] ConnectionTestRequest request)
    {
        try
        {
            var isConnected = await _oracleService.TestConnectionAsync(request.ConnectionString);
            
            if (!isConnected)
            {
                return Ok(new ConnectionTestResult
                {
                    Success = false,
                    Message = "Connection failed. Please check your connection string."
                });
            }

            var version = await _oracleService.GetVersionAsync(request.ConnectionString);
            var schemas = await _oracleService.GetSchemasAsync(request.ConnectionString);

            _logger.LogInformation("Oracle connection test successful: {Version}", version);

            return Ok(new ConnectionTestResult
            {
                Success = true,
                Message = "Connection successful!",
                Version = version,
                Schemas = schemas
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Oracle connection test failed");
            return Ok(new ConnectionTestResult
            {
                Success = false,
                Message = $"Connection failed: {ex.Message}"
            });
        }
    }

    /// <summary>
    /// PostgreSQL bağlantısını test eder
    /// </summary>
    [HttpPost("test/postgres")]
    public async Task<ActionResult<ConnectionTestResult>> TestPostgresConnection([FromBody] ConnectionTestRequest request)
    {
        try
        {
            var isConnected = await _postgresService.TestConnectionAsync(request.ConnectionString);
            
            if (!isConnected)
            {
                return Ok(new ConnectionTestResult
                {
                    Success = false,
                    Message = "Connection failed. Please check your connection string."
                });
            }

            var version = await _postgresService.GetVersionAsync(request.ConnectionString);

            _logger.LogInformation("PostgreSQL connection test successful: {Version}", version);

            return Ok(new ConnectionTestResult
            {
                Success = true,
                Message = "Connection successful!",
                Version = version
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "PostgreSQL connection test failed");
            return Ok(new ConnectionTestResult
            {
                Success = false,
                Message = $"Connection failed: {ex.Message}"
            });
        }
    }

    /// <summary>
    /// Oracle şemalarını listeler
    /// </summary>
    [HttpPost("oracle/schemas")]
    public async Task<ActionResult<List<string>>> GetOracleSchemas([FromBody] ConnectionTestRequest request)
    {
        try
        {
            var schemas = await _oracleService.GetSchemasAsync(request.ConnectionString);
            return Ok(schemas);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get Oracle schemas");
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Oracle tablolarını listeler
    /// </summary>
    [HttpPost("oracle/tables")]
    public async Task<ActionResult<List<TableInfoDto>>> GetOracleTables([FromBody] GetTablesRequest request)
    {
        try
        {
            var tables = await _oracleService.GetTablesAsync(request.ConnectionString, request.Schema);
            return Ok(tables.Select(t => new TableInfoDto
            {
                SchemaName = t.SchemaName,
                TableName = t.TableName,
                RowCount = t.RowCount,
                SizeFormatted = t.SizeFormatted
            }).ToList());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get Oracle tables");
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Seçilen tablonun satır sayısını hesaplar
    /// </summary>
    [HttpPost("oracle/table-rowcount")]
    public async Task<ActionResult<TableRowCountResult>> GetTableRowCount([FromBody] TableRowCountRequest request)
    {
        try
        {
            var rowCount = await _oracleService.GetRowCountAsync(
                request.ConnectionString, 
                request.Schema, 
                request.TableName);
            
            return Ok(new TableRowCountResult
            {
                Schema = request.Schema,
                TableName = request.TableName,
                RowCount = rowCount
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get row count for {Schema}.{Table}", request.Schema, request.TableName);
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Tablonun partition'lı olup olmadığını kontrol eder
    /// </summary>
    [HttpPost("oracle/table-partitioned")]
    public async Task<ActionResult<TablePartitionedResult>> IsTablePartitioned([FromBody] TableRowCountRequest request)
    {
        try
        {
            var isPartitioned = await _oracleService.IsTablePartitionedAsync(
                request.ConnectionString, 
                request.Schema, 
                request.TableName);
            
            return Ok(new TablePartitionedResult
            {
                Schema = request.Schema,
                TableName = request.TableName,
                IsPartitioned = isPartitioned
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check if table is partitioned {Schema}.{Table}", request.Schema, request.TableName);
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Tablonun partition yapısı bilgisini alır
    /// </summary>
    [HttpPost("oracle/partitioning-info")]
    public async Task<ActionResult<PartitioningInfoResult>> GetPartitioningInfo([FromBody] TableRowCountRequest request)
    {
        try
        {
            var info = await _oracleService.GetPartitioningInfoAsync(
                request.ConnectionString, 
                request.Schema, 
                request.TableName);
            
            if (info == null)
            {
                return Ok(new PartitioningInfoResult
                {
                    Schema = request.Schema,
                    TableName = request.TableName,
                    IsPartitioned = false
                });
            }
            
            return Ok(new PartitioningInfoResult
            {
                Schema = request.Schema,
                TableName = request.TableName,
                IsPartitioned = true,
                PartitionType = info.PartitionType,
                SubpartitionType = info.SubpartitionType,
                PartitionKeyColumns = info.PartitionKeyColumns,
                SubpartitionKeyColumns = info.SubpartitionKeyColumns,
                PartitionCount = info.PartitionCount
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get partitioning info for {Schema}.{Table}", request.Schema, request.TableName);
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Tablonun partition listesini alır
    /// </summary>
    [HttpPost("oracle/table-partitions")]
    public async Task<ActionResult<TablePartitionsResult>> GetTablePartitions([FromBody] TableRowCountRequest request)
    {
        try
        {
            var partitions = await _oracleService.GetPartitionsAsync(
                request.ConnectionString, 
                request.Schema, 
                request.TableName);
            
            return Ok(new TablePartitionsResult
            {
                Schema = request.Schema,
                TableName = request.TableName,
                Partitions = partitions.Select(p => new PartitionDto
                {
                    PartitionName = p.PartitionName,
                    HighValue = p.HighValue,
                    RowCount = p.RowCount,
                    PartitionPosition = p.PartitionPosition
                }).ToList()
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get partitions for {Schema}.{Table}", request.Schema, request.TableName);
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Partition'ın satır sayısını hesaplar
    /// </summary>
    [HttpPost("oracle/partition-rowcount")]
    public async Task<ActionResult<PartitionRowCountResult>> GetPartitionRowCount([FromBody] PartitionRowCountRequest request)
    {
        try
        {
            var rowCount = await _oracleService.GetPartitionRowCountAsync(
                request.ConnectionString, 
                request.Schema, 
                request.TableName,
                request.PartitionName);
            
            return Ok(new PartitionRowCountResult
            {
                Schema = request.Schema,
                TableName = request.TableName,
                PartitionName = request.PartitionName,
                RowCount = rowCount
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get row count for partition {Schema}.{Table}.{Partition}", 
                request.Schema, request.TableName, request.PartitionName);
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Tablonun subpartition'lı olup olmadığını kontrol eder
    /// </summary>
    [HttpPost("oracle/has-subpartitions")]
    public async Task<ActionResult<HasSubpartitionsResult>> HasSubpartitions([FromBody] TableRowCountRequest request)
    {
        try
        {
            var hasSubpartitions = await _oracleService.HasSubpartitionsAsync(
                request.ConnectionString, 
                request.Schema, 
                request.TableName);
            
            return Ok(new HasSubpartitionsResult
            {
                Schema = request.Schema,
                TableName = request.TableName,
                HasSubpartitions = hasSubpartitions
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check subpartitions for {Schema}.{Table}", request.Schema, request.TableName);
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Partition'ın subpartition listesini alır
    /// </summary>
    [HttpPost("oracle/subpartitions")]
    public async Task<ActionResult<SubpartitionsResult>> GetSubpartitions([FromBody] PartitionRowCountRequest request)
    {
        try
        {
            var subpartitions = await _oracleService.GetSubpartitionsAsync(
                request.ConnectionString, 
                request.Schema, 
                request.TableName,
                request.PartitionName);
            
            return Ok(new SubpartitionsResult
            {
                Schema = request.Schema,
                TableName = request.TableName,
                PartitionName = request.PartitionName,
                Subpartitions = subpartitions.Select(sp => new SubpartitionDto
                {
                    SubpartitionName = sp.SubpartitionName,
                    PartitionName = sp.PartitionName,
                    HighValue = sp.HighValue,
                    RowCount = sp.RowCount,
                    SubpartitionPosition = sp.SubpartitionPosition
                }).ToList()
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get subpartitions for {Schema}.{Table}.{Partition}", 
                request.Schema, request.TableName, request.PartitionName);
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Subpartition'ın satır sayısını hesaplar
    /// </summary>
    [HttpPost("oracle/subpartition-rowcount")]
    public async Task<ActionResult<SubpartitionRowCountResult>> GetSubpartitionRowCount([FromBody] SubpartitionRowCountRequest request)
    {
        try
        {
            var rowCount = await _oracleService.GetSubpartitionRowCountAsync(
                request.ConnectionString, 
                request.Schema, 
                request.TableName,
                request.SubpartitionName);
            
            return Ok(new SubpartitionRowCountResult
            {
                Schema = request.Schema,
                TableName = request.TableName,
                SubpartitionName = request.SubpartitionName,
                RowCount = rowCount
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get row count for subpartition {Schema}.{Table}.{Subpartition}", 
                request.Schema, request.TableName, request.SubpartitionName);
            return BadRequest(new { error = ex.Message });
        }
    }
}

#region DTOs

public class ConnectionTestRequest
{
    public string ConnectionString { get; set; } = string.Empty;
}

public class GetTablesRequest
{
    public string ConnectionString { get; set; } = string.Empty;
    public string? Schema { get; set; }
}

public class ConnectionTestResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? Version { get; set; }
    public List<string>? Schemas { get; set; }
}

public class TableInfoDto
{
    public string SchemaName { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public long RowCount { get; set; }
    public string SizeFormatted { get; set; } = string.Empty;
}

public class TableRowCountRequest
{
    public string ConnectionString { get; set; } = string.Empty;
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
}

public class TableRowCountResult
{
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public long RowCount { get; set; }
}

public class TablePartitionedResult
{
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public bool IsPartitioned { get; set; }
}

public class TablePartitionsResult
{
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public List<PartitionDto> Partitions { get; set; } = new();
}

public class PartitionDto
{
    public string PartitionName { get; set; } = string.Empty;
    public string HighValue { get; set; } = string.Empty;
    public long RowCount { get; set; }
    public int PartitionPosition { get; set; }
}

public class PartitionRowCountRequest
{
    public string ConnectionString { get; set; } = string.Empty;
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string PartitionName { get; set; } = string.Empty;
}

public class PartitionRowCountResult
{
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string PartitionName { get; set; } = string.Empty;
    public long RowCount { get; set; }
}

public class HasSubpartitionsResult
{
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public bool HasSubpartitions { get; set; }
}

public class SubpartitionsResult
{
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string PartitionName { get; set; } = string.Empty;
    public List<SubpartitionDto> Subpartitions { get; set; } = new();
}

public class SubpartitionDto
{
    public string SubpartitionName { get; set; } = string.Empty;
    public string PartitionName { get; set; } = string.Empty;
    public string HighValue { get; set; } = string.Empty;
    public long RowCount { get; set; }
    public int SubpartitionPosition { get; set; }
}

public class SubpartitionRowCountRequest
{
    public string ConnectionString { get; set; } = string.Empty;
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string SubpartitionName { get; set; } = string.Empty;
}

public class SubpartitionRowCountResult
{
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string SubpartitionName { get; set; } = string.Empty;
    public long RowCount { get; set; }
}

public class PartitioningInfoResult
{
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public bool IsPartitioned { get; set; }
    public string PartitionType { get; set; } = string.Empty;
    public string SubpartitionType { get; set; } = string.Empty;
    public List<string> PartitionKeyColumns { get; set; } = new();
    public List<string> SubpartitionKeyColumns { get; set; } = new();
    public int PartitionCount { get; set; }
}

#endregion

