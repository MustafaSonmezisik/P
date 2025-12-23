using PostOra.Core.Entities;

namespace PostOra.Core.Interfaces;

/// <summary>
/// Veritabanı işlemleri için ortak arayüz
/// </summary>
public interface IDatabaseService
{
    /// <summary>
    /// Bağlantıyı test eder
    /// </summary>
    Task<bool> TestConnectionAsync(string connectionString, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Veritabanı sürümünü alır
    /// </summary>
    Task<string> GetVersionAsync(string connectionString, CancellationToken cancellationToken = default);
}

/// <summary>
/// Oracle veritabanı işlemleri
/// </summary>
public interface IOracleService : IDatabaseService
{
    /// <summary>
    /// Tüm şemaları listeler
    /// </summary>
    Task<List<string>> GetSchemasAsync(string connectionString, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Şemadaki tabloları listeler
    /// </summary>
    Task<List<TableMigrationInfo>> GetTablesAsync(string connectionString, string? schemaName = null, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tablo kolon bilgilerini alır
    /// </summary>
    Task<List<ColumnInfo>> GetColumnsAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tablodan veri okur (streaming) - LEGACY: ROW_NUMBER bazlı (küçük tablolar için)
    /// </summary>
    IAsyncEnumerable<Dictionary<string, object?>> ReadDataAsync(
        string connectionString, 
        string schemaName, 
        string tableName, 
        int batchSize,
        long offset = 0,
        string? primaryKeyColumn = null,
        CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tablodan veri okur (cursor-based streaming) - BÜYÜK VERİ İÇİN ÖNERİLEN
    /// Primary key bazlı cursor kullanarak okur, ROW_NUMBER'dan çok daha hızlı
    /// </summary>
    /// <param name="connection">Açık Oracle connection (tek connection yeniden kullanılır)</param>
    /// <param name="schemaName">Şema adı</param>
    /// <param name="tableName">Tablo adı</param>
    /// <param name="batchSize">Batch boyutu</param>
    /// <param name="primaryKeyColumn">Primary key kolon adı</param>
    /// <param name="primaryKeyType">Primary key veri tipi</param>
    /// <param name="lastKeyValue">Son okunan key değeri (resume için)</param>
    /// <param name="cancellationToken">İptal token</param>
    /// <returns>Her satır için dictionary ve son key değeri</returns>
    IAsyncEnumerable<(Dictionary<string, object?> Row, string? LastKeyValue)> ReadDataWithCursorAsync(
        string connectionString,
        string schemaName,
        string tableName,
        int batchSize,
        string primaryKeyColumn,
        string primaryKeyType,
        string? lastKeyValue = null,
        CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tablo satır sayısını alır
    /// </summary>
    Task<long> GetRowCountAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Primary key kolon tipini alır
    /// </summary>
    Task<string?> GetPrimaryKeyTypeAsync(string connectionString, string schemaName, string tableName, string primaryKeyColumn, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// CREATE TABLE DDL'ini Oracle formatında alır
    /// </summary>
    Task<string> GetTableDdlAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// İndeks bilgilerini alır
    /// </summary>
    Task<List<IndexInfo>> GetIndexesAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Constraint bilgilerini alır
    /// </summary>
    Task<List<ConstraintInfo>> GetConstraintsAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Sequence bilgilerini alır
    /// </summary>
    Task<List<SequenceInfo>> GetSequencesAsync(string connectionString, string? schemaName = null, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tablonun partition'lı olup olmadığını kontrol eder
    /// </summary>
    Task<bool> IsTablePartitionedAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tablonun partition yapısı bilgisini alır (tip, key kolonlar)
    /// </summary>
    Task<PartitioningInfo?> GetPartitioningInfoAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tablonun partition listesini alır
    /// </summary>
    Task<List<PartitionInfo>> GetPartitionsAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Partition'ın satır sayısını alır
    /// </summary>
    Task<long> GetPartitionRowCountAsync(string connectionString, string schemaName, string tableName, string partitionName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Partition'dan veri okur (cursor-based streaming)
    /// </summary>
    IAsyncEnumerable<(Dictionary<string, object?> Row, string? LastKeyValue)> ReadPartitionDataWithCursorAsync(
        string connectionString,
        string schemaName,
        string tableName,
        string partitionName,
        int batchSize,
        string primaryKeyColumn,
        string primaryKeyType,
        string? lastKeyValue = null,
        CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tablonun subpartition'lı olup olmadığını kontrol eder (composite partitioning)
    /// </summary>
    Task<bool> HasSubpartitionsAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Partition'ın subpartition listesini alır
    /// </summary>
    Task<List<SubpartitionInfo>> GetSubpartitionsAsync(string connectionString, string schemaName, string tableName, string partitionName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Subpartition'ın satır sayısını alır
    /// </summary>
    Task<long> GetSubpartitionRowCountAsync(string connectionString, string schemaName, string tableName, string subpartitionName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Subpartition'dan veri okur (cursor-based streaming)
    /// </summary>
    IAsyncEnumerable<(Dictionary<string, object?> Row, string? LastKeyValue)> ReadSubpartitionDataWithCursorAsync(
        string connectionString,
        string schemaName,
        string tableName,
        string subpartitionName,
        int batchSize,
        string primaryKeyColumn,
        string primaryKeyType,
        string? lastKeyValue = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// PostgreSQL veritabanı işlemleri
/// </summary>
public interface IPostgresService : IDatabaseService
{
    /// <summary>
    /// Şema oluşturur
    /// </summary>
    Task CreateSchemaAsync(string connectionString, string schemaName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tablo oluşturur
    /// </summary>
    Task CreateTableAsync(string connectionString, string schemaName, string tableName, List<ColumnInfo> columns, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tabloyu temizler
    /// </summary>
    Task TruncateTableAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Toplu veri yazar (COPY komutu ile)
    /// </summary>
    Task<int> BulkInsertAsync(
        string connectionString, 
        string schemaName, 
        string tableName, 
        List<ColumnInfo> columns,
        IEnumerable<Dictionary<string, object?>> rows, 
        CancellationToken cancellationToken = default);
    
    /// <summary>
    /// PostgreSQL connection açar (büyük veri için connection reuse)
    /// </summary>
    Task<object> OpenConnectionAsync(string connectionString, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Açık connection üzerinden bulk insert yapar (connection reuse)
    /// BÜYÜK VERİ İÇİN ÖNERİLEN - Connection açma/kapama overhead'ı yok
    /// </summary>
    Task<int> BulkInsertWithConnectionAsync(
        object connection,
        string schemaName,
        string tableName,
        List<ColumnInfo> columns,
        IEnumerable<Dictionary<string, object?>> rows,
        CancellationToken cancellationToken = default);
    
    /// <summary>
    /// İndeks oluşturur
    /// </summary>
    Task CreateIndexAsync(string connectionString, string schemaName, IndexInfo index, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Constraint oluşturur
    /// </summary>
    Task CreateConstraintAsync(string connectionString, string schemaName, ConstraintInfo constraint, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Sequence oluşturur
    /// </summary>
    Task CreateSequenceAsync(string connectionString, string schemaName, SequenceInfo sequence, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tablo var mı kontrol eder
    /// </summary>
    Task<bool> TableExistsAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// DDL çalıştırır
    /// </summary>
    Task ExecuteDdlAsync(string connectionString, string ddl, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Partitioned tablo oluşturur (ana tablo)
    /// </summary>
    Task CreatePartitionedTableAsync(
        string connectionString, 
        string schemaName, 
        string tableName, 
        List<ColumnInfo> columns,
        string partitionType,
        List<string> partitionKeyColumns,
        CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Partition (child table) oluşturur
    /// </summary>
    Task CreatePartitionAsync(
        string connectionString,
        string schemaName,
        string tableName,
        string partitionName,
        string partitionType,
        string? fromValue,
        string? toValue,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// İndeks bilgisi
/// </summary>
public class IndexInfo
{
    public string IndexName { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public List<string> Columns { get; set; } = new();
    public bool IsUnique { get; set; }
    public bool IsPrimaryKey { get; set; }
    public string? FilterCondition { get; set; }
}

/// <summary>
/// Constraint bilgisi
/// </summary>
public class ConstraintInfo
{
    public string ConstraintName { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public ConstraintType Type { get; set; }
    public List<string> Columns { get; set; } = new();
    public string? ReferencedTable { get; set; }
    public List<string> ReferencedColumns { get; set; } = new();
    public string? CheckClause { get; set; }
}

public enum ConstraintType
{
    PrimaryKey,
    ForeignKey,
    Unique,
    Check,
    NotNull
}

/// <summary>
/// Sequence bilgisi
/// </summary>
public class SequenceInfo
{
    public string SchemaName { get; set; } = string.Empty;
    public string SequenceName { get; set; } = string.Empty;
    public long StartValue { get; set; } = 1;
    public long IncrementBy { get; set; } = 1;
    public long MinValue { get; set; } = 1;
    public long MaxValue { get; set; } = long.MaxValue;
    public bool IsCyclic { get; set; }
    public long CurrentValue { get; set; }
}

