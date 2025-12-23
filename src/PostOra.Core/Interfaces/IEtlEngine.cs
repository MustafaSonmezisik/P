using PostOra.Core.Entities;

namespace PostOra.Core.Interfaces;

/// <summary>
/// ETL işlemlerini yöneten ana motor
/// </summary>
public interface IEtlEngine
{
    /// <summary>
    /// Kaynak veritabanını analiz eder ve migrasyon planı oluşturur
    /// </summary>
    Task<MigrationJob> AnalyzeSourceAsync(MigrationJob job, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Migrasyon işlemini başlatır
    /// </summary>
    Task<MigrationJob> StartMigrationAsync(Guid jobId, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Migrasyon işlemini duraklatır
    /// </summary>
    Task PauseMigrationAsync(Guid jobId, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Migrasyon işlemini devam ettirir
    /// </summary>
    Task ResumeMigrationAsync(Guid jobId, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Migrasyon işlemini iptal eder
    /// </summary>
    Task CancelMigrationAsync(Guid jobId, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tek bir tabloyu migrate eder
    /// </summary>
    Task MigrateTableAsync(Guid jobId, string schemaName, string tableName, CancellationToken cancellationToken = default);
}

/// <summary>
/// Veri tipi dönüşümleri için servis
/// </summary>
public interface ITypeConverter
{
    /// <summary>
    /// Oracle veri tipini PostgreSQL veri tipine dönüştürür
    /// </summary>
    string ConvertOracleToPostgres(string oracleType, int? maxLength = null, int? precision = null, int? scale = null);
    
    /// <summary>
    /// Oracle değerini PostgreSQL için uygun formata dönüştürür
    /// </summary>
    object? ConvertValue(object? value, string oracleType, string postgresType);
}

/// <summary>
/// İlerleme raporlama arayüzü
/// </summary>
public interface IMigrationProgressReporter
{
    /// <summary>
    /// Genel ilerlemeyi raporlar
    /// </summary>
    Task ReportProgressAsync(MigrationJob job, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Tablo ilerleme raporlar
    /// </summary>
    Task ReportTableProgressAsync(Guid jobId, TableMigrationInfo table, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Hata raporlar
    /// </summary>
    Task ReportErrorAsync(Guid jobId, string tableName, string error, CancellationToken cancellationToken = default);
}

/// <summary>
/// İş durumu yönetimi
/// </summary>
public interface IMigrationJobStore
{
    Task<MigrationJob?> GetAsync(Guid id, CancellationToken cancellationToken = default);
    Task<List<MigrationJob>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<MigrationJob> CreateAsync(MigrationJob job, CancellationToken cancellationToken = default);
    Task UpdateAsync(MigrationJob job, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}

