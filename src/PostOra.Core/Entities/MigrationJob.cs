namespace PostOra.Core.Entities;

/// <summary>
/// Veri aktarım işinin durumunu temsil eder
/// </summary>
public class MigrationJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    
    // Bağlantı bilgileri
    public string SourceConnectionString { get; set; } = string.Empty;
    public string TargetConnectionString { get; set; } = string.Empty;
    
    // Durum bilgileri
    public MigrationStatus Status { get; set; } = MigrationStatus.Pending;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    
    // İlerleme bilgileri
    public long TotalRows { get; set; }
    public long ProcessedRows { get; set; }
    public long FailedRows { get; set; }
    public int TotalTables { get; set; }
    public int CompletedTables { get; set; }
    
    // Hata bilgisi
    public string? LastError { get; set; }
    
    // Ayarlar
    public MigrationSettings Settings { get; set; } = new();
    
    // Tablo detayları
    public List<TableMigrationInfo> Tables { get; set; } = new();
    
    public double ProgressPercentage => TotalRows > 0 
        ? Math.Round((double)ProcessedRows / TotalRows * 100, 2) 
        : 0;
    
    public TimeSpan? ElapsedTime => StartedAt.HasValue 
        ? (CompletedAt ?? DateTime.UtcNow) - StartedAt.Value 
        : null;
    
    public long EstimatedRowsPerSecond => ElapsedTime.HasValue && ElapsedTime.Value.TotalSeconds > 0
        ? (long)(ProcessedRows / ElapsedTime.Value.TotalSeconds)
        : 0;
}

public enum MigrationStatus
{
    Pending,
    Analyzing,
    InProgress,
    Paused,
    Completed,
    Failed,
    Cancelled
}

public class MigrationSettings
{
    /// <summary>
    /// Paralel worker sayısı (büyük veri için 4-16 arası önerilir)
    /// </summary>
    public int ParallelWorkers { get; set; } = 4;
    
    /// <summary>
    /// Her batch'te işlenecek satır sayısı
    /// </summary>
    public int BatchSize { get; set; } = 10000;
    
    /// <summary>
    /// Şema da taşınsın mı?
    /// </summary>
    public bool MigrateSchema { get; set; } = true;
    
    /// <summary>
    /// İndeksler taşınsın mı?
    /// </summary>
    public bool MigrateIndexes { get; set; } = true;
    
    /// <summary>
    /// Constraint'ler taşınsın mı?
    /// </summary>
    public bool MigrateConstraints { get; set; } = true;
    
    /// <summary>
    /// Sequence'lar taşınsın mı?
    /// </summary>
    public bool MigrateSequences { get; set; } = true;
    
    /// <summary>
    /// Hedefte var olan tabloları temizle
    /// </summary>
    public bool TruncateTargetTables { get; set; } = false;
    
    /// <summary>
    /// Hata durumunda devam et
    /// </summary>
    public bool ContinueOnError { get; set; } = true;
    
    /// <summary>
    /// Sadece belirli şemaları taşı (boşsa tümü)
    /// </summary>
    public List<string> IncludeSchemas { get; set; } = new();
    
    /// <summary>
    /// Bu şemaları hariç tut
    /// </summary>
    public List<string> ExcludeSchemas { get; set; } = new() { "SYS", "SYSTEM", "DBSNMP", "OUTLN" };
    
    /// <summary>
    /// Sadece belirli tabloları taşı (boşsa tümü)
    /// </summary>
    public List<string> IncludeTables { get; set; } = new();
    
    /// <summary>
    /// Bu tabloları hariç tut
    /// </summary>
    public List<string> ExcludeTables { get; set; } = new();
    
    /// <summary>
    /// PostgreSQL hedef şema adı
    /// Null ise Oracle şemasının küçük harfli hali kullanılır
    /// </summary>
    public string? TargetSchema { get; set; }
    
    /// <summary>
    /// PostgreSQL hedef tablo adı
    /// Null ise Oracle tablo adının küçük harfli hali kullanılır
    /// </summary>
    public string? TargetTableName { get; set; }
    
    /// <summary>
    /// Seçilen partition adı (partition bazlı aktarım için)
    /// Null ise tüm tablo aktarılır
    /// </summary>
    public string? SelectedPartition { get; set; }
    
    /// <summary>
    /// Seçilen subpartition adı (composite partition için)
    /// Null ise tüm partition aktarılır
    /// </summary>
    public string? SelectedSubpartition { get; set; }
    
    /// <summary>
    /// Hedefte de partition yapısı oluşturulsun mu?
    /// </summary>
    public bool CreatePartitionInTarget { get; set; } = false;
    
    /// <summary>
    /// Partition tipi (RANGE, LIST, HASH) - Oracle'dan alınır
    /// </summary>
    public string? PartitionType { get; set; }
    
    /// <summary>
    /// Partition key kolonları
    /// </summary>
    public List<string> PartitionKeyColumns { get; set; } = new();
    
    /// <summary>
    /// Seçilen partition'ın HIGH_VALUE değeri (PostgreSQL partition sınırları için)
    /// </summary>
    public string? PartitionHighValue { get; set; }
}

public class TableMigrationInfo
{
    public string SchemaName { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string FullName => $"{SchemaName}.{TableName}";
    
    /// <summary>
    /// Partition bilgisi (partition'lı tablo ise tam isim: TableName.PartitionName)
    /// </summary>
    public string FullNameWithPartition => string.IsNullOrEmpty(PartitionName) 
        ? FullName 
        : $"{FullName} PARTITION({PartitionName})";
    
    public long RowCount { get; set; }
    public long ProcessedRows { get; set; }
    public long FailedRows { get; set; }
    public long SizeInBytes { get; set; }
    
    public TableMigrationStatus Status { get; set; } = TableMigrationStatus.Pending;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? ErrorMessage { get; set; }
    
    public List<ColumnInfo> Columns { get; set; } = new();
    public string? PrimaryKeyColumn { get; set; }
    
    /// <summary>
    /// Resume için: Son okunan primary key değeri (cursor-based okuma için)
    /// </summary>
    public string? LastPrimaryKeyValue { get; set; }
    
    /// <summary>
    /// Primary key'in veri tipi (NUMBER, VARCHAR2, etc.)
    /// </summary>
    public string? PrimaryKeyType { get; set; }
    
    /// <summary>
    /// Tablo partition'lı mı?
    /// </summary>
    public bool IsPartitioned { get; set; }
    
    /// <summary>
    /// Seçilen partition adı (null ise tüm tablo aktarılır)
    /// </summary>
    public string? PartitionName { get; set; }
    
    /// <summary>
    /// Mevcut partition listesi (partition'lı tablolar için)
    /// </summary>
    public List<PartitionInfo> Partitions { get; set; } = new();
    
    public double ProgressPercentage => RowCount > 0 
        ? Math.Round((double)ProcessedRows / RowCount * 100, 2) 
        : 0;
        
    public string SizeFormatted => FormatBytes(SizeInBytes);
    
    private static string FormatBytes(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        int order = 0;
        double size = bytes;
        while (size >= 1024 && order < sizes.Length - 1)
        {
            order++;
            size /= 1024;
        }
        return $"{size:0.##} {sizes[order]}";
    }
}

public enum TableMigrationStatus
{
    Pending,
    Analyzing,
    InProgress,
    Completed,
    Failed,
    Skipped
}

public class ColumnInfo
{
    public string Name { get; set; } = string.Empty;
    public string OracleType { get; set; } = string.Empty;
    public string PostgresType { get; set; } = string.Empty;
    public bool IsNullable { get; set; }
    public int? MaxLength { get; set; }
    public int? Precision { get; set; }
    public int? Scale { get; set; }
    public bool IsPrimaryKey { get; set; }
}

/// <summary>
/// Oracle partition bilgisi
/// </summary>
public class PartitionInfo
{
    public string PartitionName { get; set; } = string.Empty;
    public string HighValue { get; set; } = string.Empty;
    public long RowCount { get; set; }
    public long SizeInBytes { get; set; }
    public int PartitionPosition { get; set; }
    
    /// <summary>
    /// Subpartition'lar (composite partitioning için)
    /// </summary>
    public List<SubpartitionInfo> Subpartitions { get; set; } = new();
    
    /// <summary>
    /// Bu partition subpartition'lara sahip mi?
    /// </summary>
    public bool HasSubpartitions => Subpartitions.Count > 0;
    
    public string SizeFormatted => FormatBytes(SizeInBytes);
    
    private static string FormatBytes(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        int order = 0;
        double size = bytes;
        while (size >= 1024 && order < sizes.Length - 1)
        {
            order++;
            size /= 1024;
        }
        return $"{size:0.##} {sizes[order]}";
    }
}

/// <summary>
/// Oracle tablo partition yapısı bilgisi
/// </summary>
public class PartitioningInfo
{
    /// <summary>
    /// Partition tipi (RANGE, LIST, HASH)
    /// </summary>
    public string PartitionType { get; set; } = string.Empty;
    
    /// <summary>
    /// Subpartition tipi (RANGE, LIST, HASH, NONE)
    /// </summary>
    public string SubpartitionType { get; set; } = "NONE";
    
    /// <summary>
    /// Partition key kolonları
    /// </summary>
    public List<string> PartitionKeyColumns { get; set; } = new();
    
    /// <summary>
    /// Subpartition key kolonları (varsa)
    /// </summary>
    public List<string> SubpartitionKeyColumns { get; set; } = new();
    
    /// <summary>
    /// Partition sayısı
    /// </summary>
    public int PartitionCount { get; set; }
}

/// <summary>
/// Oracle subpartition bilgisi (composite partitioning için)
/// </summary>
public class SubpartitionInfo
{
    public string SubpartitionName { get; set; } = string.Empty;
    public string PartitionName { get; set; } = string.Empty;
    public string HighValue { get; set; } = string.Empty;
    public long RowCount { get; set; }
    public long SizeInBytes { get; set; }
    public int SubpartitionPosition { get; set; }
    
    public string SizeFormatted => FormatBytes(SizeInBytes);
    
    private static string FormatBytes(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        int order = 0;
        double size = bytes;
        while (size >= 1024 && order < sizes.Length - 1)
        {
            order++;
            size /= 1024;
        }
        return $"{size:0.##} {sizes[order]}";
    }
}

