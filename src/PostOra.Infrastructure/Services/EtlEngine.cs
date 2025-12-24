using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using PostOra.Core.Entities;
using PostOra.Core.Interfaces;

namespace PostOra.Infrastructure.Services;

/// <summary>
/// ETL işlemlerini yöneten ana motor
/// </summary>
public class EtlEngine : IEtlEngine
{
    private readonly IOracleService _oracleService;
    private readonly IPostgresService _postgresService;
    private readonly ITypeConverter _typeConverter;
    private readonly IMigrationJobStore _jobStore;
    private readonly IMigrationProgressReporter _progressReporter;
    private readonly IErrorLogService _errorLogService;
    private readonly ILogger<EtlEngine> _logger;
    
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _cancellationTokens = new();
    private readonly ConcurrentDictionary<Guid, bool> _pausedJobs = new();

    public EtlEngine(
        IOracleService oracleService,
        IPostgresService postgresService,
        ITypeConverter typeConverter,
        IMigrationJobStore jobStore,
        IMigrationProgressReporter progressReporter,
        IErrorLogService errorLogService,
        ILogger<EtlEngine> logger)
    {
        _oracleService = oracleService;
        _postgresService = postgresService;
        _typeConverter = typeConverter;
        _jobStore = jobStore;
        _progressReporter = progressReporter;
        _errorLogService = errorLogService;
        _logger = logger;
    }

    public async Task<MigrationJob> AnalyzeSourceAsync(MigrationJob job, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Analyzing source database for job {JobId}", job.Id);
        
        job.Status = MigrationStatus.Analyzing;
        await _jobStore.UpdateAsync(job, cancellationToken);
        
        try
        {
            // Şemaları al
            var schemas = await _oracleService.GetSchemasAsync(job.SourceConnectionString, cancellationToken);
            
            // Filtrele
            if (job.Settings.IncludeSchemas.Count > 0)
            {
                schemas = schemas.Where(s => job.Settings.IncludeSchemas.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
            }
            
            schemas = schemas.Where(s => !job.Settings.ExcludeSchemas.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
            
            // Her şema için tabloları al
            var allTables = new List<TableMigrationInfo>();
            
            foreach (var schema in schemas)
            {
                var tables = await _oracleService.GetTablesAsync(job.SourceConnectionString, schema, cancellationToken);
                
                // Tablo filtresi
                if (job.Settings.IncludeTables.Count > 0)
                {
                    tables = tables.Where(t => job.Settings.IncludeTables.Contains(t.TableName, StringComparer.OrdinalIgnoreCase)).ToList();
                }
                
                tables = tables.Where(t => !job.Settings.ExcludeTables.Contains(t.TableName, StringComparer.OrdinalIgnoreCase)).ToList();
                
                // Kolon bilgilerini al
                foreach (var table in tables)
                {
                    table.Columns = await _oracleService.GetColumnsAsync(job.SourceConnectionString, table.SchemaName, table.TableName, cancellationToken);
                    table.PrimaryKeyColumn = table.Columns.FirstOrDefault(c => c.IsPrimaryKey)?.Name;
                    
                    // BÜYÜK VERİ İÇİN: Primary key tipini al (cursor-based okuma için)
                    if (!string.IsNullOrEmpty(table.PrimaryKeyColumn))
                    {
                        table.PrimaryKeyType = await _oracleService.GetPrimaryKeyTypeAsync(
                            job.SourceConnectionString, 
                            table.SchemaName, 
                            table.TableName, 
                            table.PrimaryKeyColumn, 
                            cancellationToken);
                        
                        _logger.LogDebug("Table {Table}: PK={PK}, Type={Type}", 
                            table.FullName, table.PrimaryKeyColumn, table.PrimaryKeyType);
                    }
                    
                    // PARTITION DESTEĞİ: Tablonun partition'lı olup olmadığını kontrol et
                    table.IsPartitioned = await _oracleService.IsTablePartitionedAsync(
                        job.SourceConnectionString, table.SchemaName, table.TableName, cancellationToken);
                    
                    if (table.IsPartitioned)
                    {
                        // Partition listesini al
                        table.Partitions = await _oracleService.GetPartitionsAsync(
                            job.SourceConnectionString, table.SchemaName, table.TableName, cancellationToken);
                        
                        _logger.LogDebug("Table {Table}: Partitioned with {Count} partitions", 
                            table.FullName, table.Partitions.Count);
                        
                        // Settings'te SUBPARTITION seçilmişse
                        if (!string.IsNullOrEmpty(job.Settings.SelectedSubpartition))
                        {
                            table.PartitionName = job.Settings.SelectedSubpartition; // Subpartition adını kullan
                            table.RowCount = await _oracleService.GetSubpartitionRowCountAsync(
                                job.SourceConnectionString, table.SchemaName, table.TableName, 
                                job.Settings.SelectedSubpartition, cancellationToken);
                            
                            _logger.LogInformation("Table {Table}: Using SUBPARTITION {Subpartition} with {RowCount:N0} rows", 
                                table.FullName, job.Settings.SelectedSubpartition, table.RowCount);
                        }
                        // Settings'te PARTITION seçilmişse (subpartition yok)
                        else if (!string.IsNullOrEmpty(job.Settings.SelectedPartition))
                        {
                            table.PartitionName = job.Settings.SelectedPartition;
                            table.RowCount = await _oracleService.GetPartitionRowCountAsync(
                                job.SourceConnectionString, table.SchemaName, table.TableName, 
                                job.Settings.SelectedPartition, cancellationToken);
                            
                            _logger.LogInformation("Table {Table}: Using partition {Partition} with {RowCount:N0} rows", 
                                table.FullName, job.Settings.SelectedPartition, table.RowCount);
                        }
                        else if (table.RowCount == 0)
                        {
                            // Tüm tablo satır sayısı
                            table.RowCount = await _oracleService.GetRowCountAsync(
                                job.SourceConnectionString, table.SchemaName, table.TableName, cancellationToken);
                        }
                    }
                    else if (table.RowCount == 0)
                    {
                        // Gerçek satır sayısını al (istatistikler güncel değilse)
                        table.RowCount = await _oracleService.GetRowCountAsync(
                            job.SourceConnectionString, table.SchemaName, table.TableName, cancellationToken);
                    }
                }
                
                allTables.AddRange(tables);
            }
            
            job.Tables = allTables;
            job.TotalTables = allTables.Count;
            job.TotalRows = allTables.Sum(t => t.RowCount);
            job.Status = MigrationStatus.Pending;
            
            await _jobStore.UpdateAsync(job, cancellationToken);
            
            _logger.LogInformation("Analysis complete for job {JobId}: {TableCount} tables, {RowCount:N0} rows", 
                job.Id, job.TotalTables, job.TotalRows);
            
            return job;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Analysis failed for job {JobId}", job.Id);
            
            // Dosyaya detaylı hata yaz
            await _errorLogService.LogErrorAsync(job.Id, "ANALYSIS", ex.Message, ex.StackTrace, new Dictionary<string, object?>
            {
                ["Phase"] = "AnalyzeSource",
                ["ExceptionType"] = ex.GetType().Name
            });
            
            job.Status = MigrationStatus.Failed;
            job.LastError = ex.Message;
            await _jobStore.UpdateAsync(job, cancellationToken);
            throw;
        }
    }

    public async Task<MigrationJob> StartMigrationAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var job = await _jobStore.GetAsync(jobId, cancellationToken);
        if (job == null)
        {
            throw new ArgumentException($"Job not found: {jobId}");
        }
        
        _logger.LogInformation("Starting migration for job {JobId}", jobId);
        
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellationTokens[jobId] = cts;
        
        job.Status = MigrationStatus.InProgress;
        job.StartedAt = DateTime.UtcNow;
        await _jobStore.UpdateAsync(job, cts.Token);
        
        try
        {
            // Log ayarları
            _logger.LogInformation("Job {JobId} settings: MigrateSchema={Schema}, MigrateIndexes={Indexes}, MigrateConstraints={Constraints}, SelectedPartition={Partition}, SelectedSubpartition={Subpartition}", 
                jobId, job.Settings.MigrateSchema, job.Settings.MigrateIndexes, job.Settings.MigrateConstraints, 
                job.Settings.SelectedPartition ?? "ALL", job.Settings.SelectedSubpartition ?? "NONE");
            
            // Şema migrasyon
            if (job.Settings.MigrateSchema)
            {
                await MigrateSchemaAsync(job, cts.Token);
            }
            
            // Veri migrasyon (paralel)
            await MigrateDataParallelAsync(job, cts.Token);
            
            // İndeks migrasyon - SADECE ayar aktifse
            if (job.Settings.MigrateIndexes)
            {
                await MigrateIndexesAsync(job, cts.Token);
            }
            else
            {
                _logger.LogInformation("Job {JobId}: Skipping index migration (disabled)", jobId);
            }
            
            // Constraint migrasyon - SADECE ayar aktifse
            if (job.Settings.MigrateConstraints)
            {
                await MigrateConstraintsAsync(job, cts.Token);
            }
            else
            {
                _logger.LogInformation("Job {JobId}: Skipping constraint migration (disabled)", jobId);
            }
            
            // Sequence migrasyon - SADECE ayar aktifse
            if (job.Settings.MigrateSequences)
            {
                await MigrateSequencesAsync(job, cts.Token);
            }
            else
            {
                _logger.LogInformation("Job {JobId}: Skipping sequence migration (disabled)", jobId);
            }
            
            job.Status = MigrationStatus.Completed;
            job.CompletedAt = DateTime.UtcNow;
            
            _logger.LogInformation("Migration completed for job {JobId} in {ElapsedTime}", 
                jobId, job.ElapsedTime);
        }
        catch (OperationCanceledException)
        {
            job.Status = _pausedJobs.ContainsKey(jobId) ? MigrationStatus.Paused : MigrationStatus.Cancelled;
            _logger.LogWarning("Migration {Status} for job {JobId}", job.Status, jobId);
            
            await _errorLogService.LogInfoAsync(jobId, $"Migration {job.Status}", new Dictionary<string, object?>
            {
                ["ProcessedRows"] = job.ProcessedRows,
                ["TotalRows"] = job.TotalRows,
                ["ElapsedTime"] = job.ElapsedTime.ToString()
            });
        }
        catch (Exception ex)
        {
            job.Status = MigrationStatus.Failed;
            job.LastError = ex.Message;
            _logger.LogError(ex, "Migration failed for job {JobId}", jobId);
            
            // DETAYLI HATA LOGLAMA
            await _errorLogService.LogErrorAsync(jobId, "MIGRATION", ex.Message, ex.StackTrace, new Dictionary<string, object?>
            {
                ["Phase"] = "StartMigration",
                ["ExceptionType"] = ex.GetType().Name,
                ["ProcessedRows"] = job.ProcessedRows,
                ["TotalRows"] = job.TotalRows,
                ["FailedRows"] = job.FailedRows,
                ["CompletedTables"] = job.CompletedTables,
                ["TotalTables"] = job.TotalTables,
                ["ElapsedTime"] = job.ElapsedTime.ToString(),
                ["InnerException"] = ex.InnerException?.Message
            });
            
            await _jobStore.UpdateAsync(job, cts.Token);
            
            // ContinueOnError aktifse hata fırlatma, sadece logla ve devam et
            if (!job.Settings.ContinueOnError)
            {
                throw;
            }
            
            _logger.LogWarning("Job {JobId}: ContinueOnError is enabled, migration will continue despite errors", jobId);
        }
        finally
        {
            await _jobStore.UpdateAsync(job, CancellationToken.None);
            _cancellationTokens.TryRemove(jobId, out _);
        }
        
        return job;
    }

    private async Task MigrateSchemaAsync(MigrationJob job, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Migrating schema for job {JobId}", job.Id);
        
        // Hedef şema: Kullanıcının belirttiği veya Oracle şemasının küçük harfli hali
        var targetSchemas = job.Tables
            .Select(t => GetTargetSchema(job, t.SchemaName))
            .Distinct()
            .ToList();
        
        foreach (var schema in targetSchemas)
        {
            _logger.LogInformation("Creating schema: {Schema}", schema);
            await _postgresService.CreateSchemaAsync(job.TargetConnectionString, schema, cancellationToken);
        }
        
        foreach (var table in job.Tables)
        {
            cancellationToken.ThrowIfCancellationRequested();
            
            var targetSchema = GetTargetSchema(job, table.SchemaName);
            var targetTable = GetTargetTableName(job, table.TableName);
            
            // Tablo zaten var mı?
            var exists = await _postgresService.TableExistsAsync(
                job.TargetConnectionString, targetSchema, targetTable, cancellationToken);
            
            if (exists && job.Settings.TruncateTargetTables)
            {
                await _postgresService.TruncateTableAsync(
                    job.TargetConnectionString, targetSchema, targetTable, cancellationToken);
            }
            else if (!exists)
            {
                // PARTITION YAPISI OLUŞTURULSUN MU?
                if (job.Settings.CreatePartitionInTarget && 
                    !string.IsNullOrEmpty(job.Settings.PartitionType) && 
                    job.Settings.PartitionKeyColumns.Count > 0)
                {
                    _logger.LogInformation("Creating PARTITIONED table {Schema}.{Table} with type {Type} on columns: {Columns}", 
                        targetSchema, targetTable, job.Settings.PartitionType, 
                        string.Join(", ", job.Settings.PartitionKeyColumns));
                    
                    // Ana partitioned tabloyu oluştur
                    await _postgresService.CreatePartitionedTableAsync(
                        job.TargetConnectionString, 
                        targetSchema, 
                        targetTable, 
                        table.Columns,
                        job.Settings.PartitionType,
                        job.Settings.PartitionKeyColumns,
                        cancellationToken);
                    
                    // Seçilen partition/subpartition için child table oluştur
                    var partitionName = job.Settings.SelectedSubpartition ?? job.Settings.SelectedPartition;
                    if (!string.IsNullOrEmpty(partitionName) && !string.IsNullOrEmpty(job.Settings.PartitionHighValue))
                    {
                        _logger.LogInformation("Creating PARTITION {Partition} with HIGH_VALUE: {HighValue}", 
                            partitionName, job.Settings.PartitionHighValue);
                        
                        // HIGH_VALUE'dan PostgreSQL sınırlarını parse et
                        var (fromValue, toValue) = ParseHighValueForPostgres(
                            job.Settings.PartitionType, 
                            job.Settings.PartitionHighValue);
                        
                        await _postgresService.CreatePartitionAsync(
                            job.TargetConnectionString,
                            targetSchema,
                            targetTable,
                            partitionName,
                            job.Settings.PartitionType,
                            fromValue,
                            toValue,
                            cancellationToken);
                    }
                    else
                    {
                        // Partition seçilmemişse DEFAULT partition oluştur
                        _logger.LogInformation("Creating DEFAULT partition for {Schema}.{Table}", targetSchema, targetTable);
                        await _postgresService.CreatePartitionAsync(
                            job.TargetConnectionString,
                            targetSchema,
                            targetTable,
                            "default",
                            "DEFAULT",
                            null,
                            null,
                            cancellationToken);
                    }
                }
                else
                {
                    // Normal (partition'sız) tablo oluştur
                    _logger.LogInformation("Creating table: {Schema}.{Table}", targetSchema, targetTable);
                    await _postgresService.CreateTableAsync(
                        job.TargetConnectionString, targetSchema, targetTable, table.Columns, cancellationToken);
                }
            }
        }
    }
    
    /// <summary>
    /// Hedef şema adını belirler
    /// </summary>
    private static string GetTargetSchema(MigrationJob job, string sourceSchema)
    {
        // Kullanıcı hedef şema belirtmişse onu kullan, yoksa kaynak şemanın küçük harfli hali
        return !string.IsNullOrEmpty(job.Settings.TargetSchema) 
            ? job.Settings.TargetSchema.ToLowerInvariant() 
            : sourceSchema.ToLowerInvariant();
    }
    
    /// <summary>
    /// Hedef tablo adını belirler
    /// </summary>
    private static string GetTargetTableName(MigrationJob job, string sourceTableName)
    {
        // Kullanıcı hedef tablo adı belirtmişse onu kullan, yoksa kaynak tablo adının küçük harfli hali
        return !string.IsNullOrEmpty(job.Settings.TargetTableName) 
            ? job.Settings.TargetTableName.ToLowerInvariant() 
            : sourceTableName.ToLowerInvariant();
    }
    
    /// <summary>
    /// Oracle HIGH_VALUE değerini PostgreSQL partition sınırlarına dönüştürür
    /// </summary>
    private static (string? FromValue, string? ToValue) ParseHighValueForPostgres(string partitionType, string highValue)
    {
        // Oracle HIGH_VALUE örnekleri:
        // RANGE: TO_DATE(' 2025-02-01 00:00:00', 'SYYYY-MM-DD HH24:MI:SS', 'NLS_CALENDAR=GREGORIAN')
        // LIST: 'VALUE1', 'VALUE2'
        // HASH: N/A (hash partitioning farklı çalışır)
        
        try
        {
            switch (partitionType.ToUpperInvariant())
            {
                case "RANGE":
                    // TO_DATE fonksiyonundan tarihi çıkar
                    var dateMatch = System.Text.RegularExpressions.Regex.Match(
                        highValue, @"(\d{4}-\d{2}-\d{2})");
                    if (dateMatch.Success)
                    {
                        var toDate = dateMatch.Groups[1].Value;
                        // Bir önceki ayı hesapla (from değeri için)
                        if (DateTime.TryParse(toDate, out var date))
                        {
                            var fromDate = date.AddMonths(-1).ToString("yyyy-MM-dd");
                            return ($"'{fromDate}'", $"'{toDate}'");
                        }
                        return ("MINVALUE", $"'{toDate}'");
                    }
                    // Sayısal değer ise
                    var numMatch = System.Text.RegularExpressions.Regex.Match(highValue, @"(\d+)");
                    if (numMatch.Success)
                    {
                        return ("MINVALUE", numMatch.Groups[1].Value);
                    }
                    break;
                    
                case "LIST":
                    // Değerleri olduğu gibi kullan
                    return (highValue, null);
                    
                case "HASH":
                    // Hash partitioning için modulus ve remainder
                    return ("1", "0"); // Tek partition varsayılan
            }
        }
        catch
        {
            // Parse hatası - varsayılan değerler kullan
        }
        
        return ("MINVALUE", "MAXVALUE");
    }

    private async Task MigrateDataParallelAsync(MigrationJob job, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting parallel data migration for job {JobId} with {Workers} workers", 
            job.Id, job.Settings.ParallelWorkers);
        
        // Tabloları boyutuna göre sırala (büyükten küçüğe)
        // Resume için: Pending VEYA InProgress (yarım kalmış) tablolar
        var sortedTables = job.Tables
            .Where(t => t.Status == TableMigrationStatus.Pending || t.Status == TableMigrationStatus.InProgress)
            .OrderByDescending(t => t.RowCount)
            .ToList();
        
        _logger.LogInformation("Job {JobId}: Found {TableCount} tables to migrate (Total tables: {TotalCount})", 
            job.Id, sortedTables.Count, job.Tables.Count);
        
        if (sortedTables.Count == 0)
        {
            _logger.LogWarning("Job {JobId}: No tables to migrate! All tables may be completed or no tables found.", job.Id);
            return;
        }
        
        var semaphore = new SemaphoreSlim(job.Settings.ParallelWorkers);
        var tasks = new List<Task>();
        
        foreach (var table in sortedTables)
        {
            await semaphore.WaitAsync(cancellationToken);
            
            // Pause kontrolü
            while (_pausedJobs.ContainsKey(job.Id))
            {
                await Task.Delay(1000, cancellationToken);
            }
            
            var tableTask = Task.Run(async () =>
            {
                try
                {
                    _logger.LogInformation("Job {JobId}: Starting migration for table {Schema}.{Table}", 
                        job.Id, table.SchemaName, table.TableName);
                    await MigrateTableDataAsync(job, table, cancellationToken);
                    _logger.LogInformation("Job {JobId}: Completed migration for table {Schema}.{Table}", 
                        job.Id, table.SchemaName, table.TableName);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Job {JobId}: Failed to migrate table {Schema}.{Table}", 
                        job.Id, table.SchemaName, table.TableName);
                    throw;
                }
                finally
                {
                    semaphore.Release();
                }
            }, cancellationToken);
            
            tasks.Add(tableTask);
        }
        
        await Task.WhenAll(tasks);
    }

    private async Task MigrateTableDataAsync(MigrationJob job, TableMigrationInfo table, CancellationToken cancellationToken)
    {
        table.Status = TableMigrationStatus.InProgress;
        table.StartedAt ??= DateTime.UtcNow; // Sadece ilk başlangıçta set et (resume için)
        await _progressReporter.ReportTableProgressAsync(job.Id, table, cancellationToken);
        
        // Partition bilgisi varsa logla
        var sourceDescription = string.IsNullOrEmpty(table.PartitionName) 
            ? $"{table.SchemaName}.{table.TableName}" 
            : $"{table.SchemaName}.{table.TableName} PARTITION({table.PartitionName})";
        
        _logger.LogInformation("Migrating {Source} ({RowCount:N0} rows)", 
            sourceDescription, table.RowCount);
        
        try
        {
            var batchSize = job.Settings.BatchSize;
            var batch = new List<Dictionary<string, object?>>(batchSize);
            
            // BÜYÜK VERİ İÇİN: PostgreSQL connection'ı bir kere aç, tüm batch'lerde kullan
            await using var pgConnection = (Npgsql.NpgsqlConnection)await _postgresService.OpenConnectionAsync(
                job.TargetConnectionString, cancellationToken);
            
            // Primary key varsa cursor-based okuma kullan (2 milyar satır için 10-100x hızlı)
            var useCursor = !string.IsNullOrEmpty(table.PrimaryKeyColumn) && !string.IsNullOrEmpty(table.PrimaryKeyType);
            
            if (useCursor)
            {
                _logger.LogInformation("{Source}: Using CURSOR-BASED reading (PK: {PK}, Type: {Type}, LastKey: {LastKey})", 
                    sourceDescription, table.PrimaryKeyColumn, table.PrimaryKeyType, table.LastPrimaryKeyValue ?? "NULL");
                
                // SUBPARTITION / PARTITION BAZLI MI YOKSA NORMAL MI?
                IAsyncEnumerable<(Dictionary<string, object?> Row, string? LastKeyValue)> dataStream;
                
                // Subpartition seçilmişse subpartition'dan oku
                if (!string.IsNullOrEmpty(job.Settings.SelectedSubpartition))
                {
                    _logger.LogInformation("Reading from SUBPARTITION: {Subpartition}", job.Settings.SelectedSubpartition);
                    dataStream = _oracleService.ReadSubpartitionDataWithCursorAsync(
                        job.SourceConnectionString,
                        table.SchemaName,
                        table.TableName,
                        job.Settings.SelectedSubpartition,
                        batchSize,
                        table.PrimaryKeyColumn!,
                        table.PrimaryKeyType!,
                        table.LastPrimaryKeyValue,
                        cancellationToken);
                }
                // Partition seçilmişse partition'dan oku
                else if (!string.IsNullOrEmpty(table.PartitionName))
                {
                    _logger.LogInformation("Reading from PARTITION: {Partition}", table.PartitionName);
                    dataStream = _oracleService.ReadPartitionDataWithCursorAsync(
                        job.SourceConnectionString,
                        table.SchemaName,
                        table.TableName,
                        table.PartitionName,
                        batchSize,
                        table.PrimaryKeyColumn!,
                        table.PrimaryKeyType!,
                        table.LastPrimaryKeyValue,
                        cancellationToken);
                }
                else
                {
                    // TÜM TABLODAN OKU
                    dataStream = _oracleService.ReadDataWithCursorAsync(
                        job.SourceConnectionString,
                        table.SchemaName,
                        table.TableName,
                        batchSize,
                        table.PrimaryKeyColumn!,
                        table.PrimaryKeyType!,
                        table.LastPrimaryKeyValue,
                        cancellationToken);
                }
                
                var batchCounter = 0; // Batch sayacı - throttle için
                await foreach (var (row, lastKeyValue) in dataStream)
                {
                    // Veri dönüşümü uygula
                    var convertedRow = new Dictionary<string, object?>();
                    foreach (var column in table.Columns)
                    {
                        if (row.TryGetValue(column.Name, out var value))
                        {
                            convertedRow[column.Name] = _typeConverter.ConvertValue(value, column.OracleType, column.PostgresType);
                        }
                    }
                    
                    batch.Add(convertedRow);
                    
                    // Son key değerini sakla (resume için)
                    table.LastPrimaryKeyValue = lastKeyValue;
                    
                    // Batch dolduğunda yaz
                    if (batch.Count >= batchSize)
                    {
                        batchCounter++;
                        await WriteBatchWithConnectionAsync(job, table, batch, pgConnection, batchCounter, cancellationToken);
                        batch.Clear();
                    }
                }
            }
            else
            {
                // Primary key yoksa eski ROW_NUMBER yöntemi (küçük tablolar için)
                _logger.LogWarning("{Source}: No primary key, using ROW_NUMBER (slower for large tables)", sourceDescription);
                
                var batchCounter = 0; // Batch sayacı - throttle için
                await foreach (var row in _oracleService.ReadDataAsync(
                    job.SourceConnectionString,
                    table.SchemaName,
                    table.TableName,
                    batchSize,
                    table.ProcessedRows, // Resume: Kaldığı satırdan başla
                    table.PrimaryKeyColumn,
                    cancellationToken))
                {
                    // Veri dönüşümü uygula
                    var convertedRow = new Dictionary<string, object?>();
                    foreach (var column in table.Columns)
                    {
                        if (row.TryGetValue(column.Name, out var value))
                        {
                            convertedRow[column.Name] = _typeConverter.ConvertValue(value, column.OracleType, column.PostgresType);
                        }
                    }
                    
                    batch.Add(convertedRow);
                    
                    // Batch dolduğunda yaz
                    if (batch.Count >= batchSize)
                    {
                        batchCounter++;
                        await WriteBatchWithConnectionAsync(job, table, batch, pgConnection, batchCounter, cancellationToken);
                        batch.Clear();
                    }
                }
            }
            
            // Kalan batch'i yaz (son batch, mutlaka kaydet)
            if (batch.Count > 0)
            {
                // Son batch için yüksek bir sayı ver ki mutlaka kaydetsin
                await WriteBatchWithConnectionAsync(job, table, batch, pgConnection, int.MaxValue, cancellationToken);
            }
            
            table.Status = TableMigrationStatus.Completed;
            table.CompletedAt = DateTime.UtcNow;
            job.CompletedTables++;
            
            // Tablo tamamlandığında kaydet
            await _jobStore.UpdateAsync(job, cancellationToken);
            
            _logger.LogInformation("Completed {Source} in {ElapsedTime}", 
                sourceDescription, table.CompletedAt - table.StartedAt);
        }
        catch (Exception ex)
        {
            table.Status = TableMigrationStatus.Failed;
            table.ErrorMessage = ex.Message;
            table.CompletedAt = DateTime.UtcNow;
            
            _logger.LogError(ex, "Failed to migrate {Source}", sourceDescription);
            
            // DETAYLI HATA LOGLAMA - DOSYAYA YAZ
            await _errorLogService.LogErrorAsync(job.Id, table.FullNameWithPartition, ex.Message, ex.StackTrace, new Dictionary<string, object?>
            {
                ["Phase"] = "MigrateTableData",
                ["ExceptionType"] = ex.GetType().Name,
                ["TableProcessedRows"] = table.ProcessedRows,
                ["TableRowCount"] = table.RowCount,
                ["TableFailedRows"] = table.FailedRows,
                ["LastPrimaryKeyValue"] = table.LastPrimaryKeyValue,
                ["PrimaryKeyColumn"] = table.PrimaryKeyColumn,
                ["PartitionName"] = table.PartitionName,
                ["IsPartitioned"] = table.IsPartitioned,
                ["BatchSize"] = job.Settings.BatchSize,
                ["ElapsedTime"] = (DateTime.UtcNow - table.StartedAt)?.ToString(),
                ["InnerException"] = ex.InnerException?.Message,
                ["InnerExceptionType"] = ex.InnerException?.GetType().Name
            });
            
            // Hata durumunda da kaydet (resume için)
            await _jobStore.UpdateAsync(job, cancellationToken);
            
            if (!job.Settings.ContinueOnError)
            {
                throw;
            }
            
            await _progressReporter.ReportErrorAsync(job.Id, table.FullNameWithPartition, ex.Message, cancellationToken);
        }
        
        await _progressReporter.ReportTableProgressAsync(job.Id, table, cancellationToken);
    }
    
    /// <summary>
    /// BÜYÜK VERİ İÇİN: Açık PostgreSQL connection kullanarak batch yaz
    /// Connection açma/kapama overhead'ı yok
    /// </summary>
    private async Task WriteBatchWithConnectionAsync(MigrationJob job, TableMigrationInfo table, 
        List<Dictionary<string, object?>> batch, Npgsql.NpgsqlConnection pgConnection, int batchCounter, CancellationToken cancellationToken)
    {
        try
        {
            // Hedef şema ve tablo adını kullan
            var targetSchema = GetTargetSchema(job, table.SchemaName);
            var targetTable = GetTargetTableName(job, table.TableName);
            
            var rowsInserted = await _postgresService.BulkInsertWithConnectionAsync(
                pgConnection,
                targetSchema,
                targetTable,
                table.Columns,
                batch,
                cancellationToken);
            
            table.ProcessedRows += rowsInserted;
            job.ProcessedRows += rowsInserted;
            
            // PERFORMANS OPTİMİZASYONU: Her batch'te değil, her 10 batch'te bir kaydet ve raporla
            // Bu sayede I/O ve network overhead'ı %90 azalır
            // Resume için LastPrimaryKeyValue her batch'te güncelleniyor, bu yeterli
            const int saveInterval = 10; // Her 10 batch'te bir kaydet
            
            if (batchCounter % saveInterval == 0 || batch.Count < job.Settings.BatchSize)
            {
                // Son batch veya interval'de kaydet
                await _jobStore.UpdateAsync(job, cancellationToken);
                await _progressReporter.ReportProgressAsync(job, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            table.FailedRows += batch.Count;
            job.FailedRows += batch.Count;
            
            _logger.LogWarning(ex, "Batch insert failed for {Schema}.{Table}, retrying row by row", 
                table.SchemaName, table.TableName);
            
            // Batch hatasını dosyaya logla
            await _errorLogService.LogWarningAsync(job.Id, table.FullNameWithPartition, 
                $"Batch insert failed ({batch.Count} rows), retrying row by row: {ex.Message}", new Dictionary<string, object?>
            {
                ["BatchSize"] = batch.Count,
                ["ProcessedRows"] = table.ProcessedRows,
                ["ExceptionType"] = ex.GetType().Name,
                ["LastPrimaryKeyValue"] = table.LastPrimaryKeyValue
            });
            
            // Batch başarısız olursa, satır satır dene (daha yavaş ama hata toleranslı)
            var targetSchema = GetTargetSchema(job, table.SchemaName);
            var targetTable = GetTargetTableName(job, table.TableName);
            
            foreach (var row in batch)
            {
                try
                {
                    await _postgresService.BulkInsertWithConnectionAsync(
                        pgConnection,
                        targetSchema,
                        targetTable,
                        table.Columns,
                        new[] { row },
                        cancellationToken);
                    
                    table.ProcessedRows++;
                    job.ProcessedRows++;
                    table.FailedRows--;
                    job.FailedRows--;
                }
                catch
                {
                    // Bu satır başarısız, devam et
                }
            }
        }
    }

    private async Task WriteBatchAsync(MigrationJob job, TableMigrationInfo table, List<Dictionary<string, object?>> batch, CancellationToken cancellationToken)
    {
        try
        {
            var rowsInserted = await _postgresService.BulkInsertAsync(
                job.TargetConnectionString,
                table.SchemaName,
                table.TableName,
                table.Columns,
                batch,
                cancellationToken);
            
            table.ProcessedRows += rowsInserted;
            job.ProcessedRows += rowsInserted;
            
            // Her batch sonrası job'ı kaydet ve ilerleme raporla
            await _jobStore.UpdateAsync(job, cancellationToken);
            await _progressReporter.ReportProgressAsync(job, cancellationToken);
        }
        catch (Exception ex)
        {
            table.FailedRows += batch.Count;
            job.FailedRows += batch.Count;
            
            _logger.LogWarning(ex, "Batch insert failed for {Schema}.{Table}, retrying row by row", 
                table.SchemaName, table.TableName);
            
            // Batch başarısız olursa, satır satır dene (daha yavaş ama hata toleranslı)
            foreach (var row in batch)
            {
                try
                {
                    await _postgresService.BulkInsertAsync(
                        job.TargetConnectionString,
                        table.SchemaName,
                        table.TableName,
                        table.Columns,
                        new[] { row },
                        cancellationToken);
                    
                    table.ProcessedRows++;
                    job.ProcessedRows++;
                    table.FailedRows--;
                    job.FailedRows--;
                }
                catch
                {
                    // Bu satır başarısız, devam et
                }
            }
        }
    }

    private async Task MigrateIndexesAsync(MigrationJob job, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Migrating indexes for job {JobId}", job.Id);
        
        foreach (var table in job.Tables.Where(t => t.Status == TableMigrationStatus.Completed))
        {
            cancellationToken.ThrowIfCancellationRequested();
            
            try
            {
                var indexes = await _oracleService.GetIndexesAsync(
                    job.SourceConnectionString, table.SchemaName, table.TableName, cancellationToken);
                
                foreach (var index in indexes.Where(i => !i.IsPrimaryKey)) // PK zaten tablo oluşturulurken eklendi
                {
                    await _postgresService.CreateIndexAsync(
                        job.TargetConnectionString, table.SchemaName, index, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to migrate indexes for {Schema}.{Table}", 
                    table.SchemaName, table.TableName);
            }
        }
    }

    private async Task MigrateConstraintsAsync(MigrationJob job, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Migrating constraints for job {JobId}", job.Id);
        
        foreach (var table in job.Tables.Where(t => t.Status == TableMigrationStatus.Completed))
        {
            cancellationToken.ThrowIfCancellationRequested();
            
            try
            {
                var constraints = await _oracleService.GetConstraintsAsync(
                    job.SourceConnectionString, table.SchemaName, table.TableName, cancellationToken);
                
                // PK zaten tablo oluşturulurken eklendi
                foreach (var constraint in constraints.Where(c => c.Type != ConstraintType.PrimaryKey))
                {
                    await _postgresService.CreateConstraintAsync(
                        job.TargetConnectionString, table.SchemaName, constraint, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to migrate constraints for {Schema}.{Table}", 
                    table.SchemaName, table.TableName);
            }
        }
    }

    private async Task MigrateSequencesAsync(MigrationJob job, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Migrating sequences for job {JobId}", job.Id);
        
        var schemas = job.Tables.Select(t => t.SchemaName).Distinct().ToList();
        
        foreach (var schema in schemas)
        {
            cancellationToken.ThrowIfCancellationRequested();
            
            try
            {
                var sequences = await _oracleService.GetSequencesAsync(
                    job.SourceConnectionString, schema, cancellationToken);
                
                foreach (var sequence in sequences)
                {
                    await _postgresService.CreateSequenceAsync(
                        job.TargetConnectionString, schema, sequence, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to migrate sequences for schema {Schema}", schema);
            }
        }
    }

    public async Task MigrateTableAsync(Guid jobId, string schemaName, string tableName, CancellationToken cancellationToken = default)
    {
        var job = await _jobStore.GetAsync(jobId, cancellationToken);
        if (job == null)
        {
            throw new ArgumentException($"Job not found: {jobId}");
        }
        
        var table = job.Tables.FirstOrDefault(t => 
            t.SchemaName.Equals(schemaName, StringComparison.OrdinalIgnoreCase) && 
            t.TableName.Equals(tableName, StringComparison.OrdinalIgnoreCase));
        
        if (table == null)
        {
            throw new ArgumentException($"Table not found: {schemaName}.{tableName}");
        }
        
        // Şemayı oluştur
        await _postgresService.CreateSchemaAsync(job.TargetConnectionString, schemaName, cancellationToken);
        
        // Tabloyu oluştur
        var exists = await _postgresService.TableExistsAsync(job.TargetConnectionString, schemaName, tableName, cancellationToken);
        if (!exists)
        {
            await _postgresService.CreateTableAsync(job.TargetConnectionString, schemaName, tableName, table.Columns, cancellationToken);
        }
        else if (job.Settings.TruncateTargetTables)
        {
            await _postgresService.TruncateTableAsync(job.TargetConnectionString, schemaName, tableName, cancellationToken);
        }
        
        // Veriyi migrate et
        table.Status = TableMigrationStatus.Pending;
        await MigrateTableDataAsync(job, table, cancellationToken);
        
        await _jobStore.UpdateAsync(job, cancellationToken);
    }

    public Task PauseMigrationAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        _pausedJobs[jobId] = true;
        _logger.LogInformation("Migration paused for job {JobId}", jobId);
        return Task.CompletedTask;
    }

    public Task ResumeMigrationAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        _pausedJobs.TryRemove(jobId, out _);
        _logger.LogInformation("Migration resumed for job {JobId}", jobId);
        return Task.CompletedTask;
    }

    public Task CancelMigrationAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        if (_cancellationTokens.TryGetValue(jobId, out var cts))
        {
            cts.Cancel();
            _logger.LogInformation("Migration cancelled for job {JobId}", jobId);
        }
        return Task.CompletedTask;
    }
}

