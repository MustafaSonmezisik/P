using System.Text;
using Npgsql;
using NpgsqlTypes;
using PostOra.Core.Entities;
using PostOra.Core.Interfaces;

namespace PostOra.Infrastructure.Services;

/// <summary>
/// PostgreSQL veritabanı işlemleri
/// </summary>
public class PostgresService : IPostgresService
{
    public async Task<bool> TestConnectionAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        try
        {
            var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
            await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
            await connection.OpenAsync(cancellationToken);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<string> GetVersionAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = new NpgsqlCommand("SELECT version()", connection);
        command.CommandTimeout = 0; // Sınırsız timeout
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result?.ToString() ?? "Unknown";
    }

    public async Task CreateSchemaAsync(string connectionString, string schemaName, CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        
        // Şema adını güvenli hale getir
        var safeSchemaName = schemaName.ToLowerInvariant();
        
        await using var command = new NpgsqlCommand($@"CREATE SCHEMA IF NOT EXISTS ""{safeSchemaName}""", connection);
        command.CommandTimeout = 0; // Sınırsız timeout
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task CreateTableAsync(string connectionString, string schemaName, string tableName, List<ColumnInfo> columns, CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        
        var safeSchemaName = schemaName.ToLowerInvariant();
        var safeTableName = tableName.ToLowerInvariant();
        
        var sb = new StringBuilder();
        sb.AppendLine($@"CREATE TABLE IF NOT EXISTS ""{safeSchemaName}"".""{safeTableName}"" (");
        
        var columnDefs = new List<string>();
        var primaryKeys = new List<string>();
        
        foreach (var column in columns)
        {
            var safeColumnName = column.Name.ToLowerInvariant();
            var nullableStr = column.IsNullable ? "" : " NOT NULL";
            columnDefs.Add($@"    ""{safeColumnName}"" {column.PostgresType}{nullableStr}");
            
            if (column.IsPrimaryKey)
            {
                primaryKeys.Add($@"""{safeColumnName}""");
            }
        }
        
        sb.AppendLine(string.Join(",\n", columnDefs));
        
        if (primaryKeys.Count > 0)
        {
            sb.AppendLine($@",    PRIMARY KEY ({string.Join(", ", primaryKeys)})");
        }
        
        sb.AppendLine(")");
        
        await using var command = new NpgsqlCommand(sb.ToString(), connection);
        command.CommandTimeout = 0; // Sınırsız timeout
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task TruncateTableAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        
        var safeSchemaName = schemaName.ToLowerInvariant();
        var safeTableName = tableName.ToLowerInvariant();
        
        await using var command = new NpgsqlCommand($@"TRUNCATE TABLE ""{safeSchemaName}"".""{safeTableName}"" CASCADE", connection);
        command.CommandTimeout = 0; // Sınırsız timeout
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<int> BulkInsertAsync(
        string connectionString,
        string schemaName,
        string tableName,
        List<ColumnInfo> columns,
        IEnumerable<Dictionary<string, object?>> rows,
        CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        
        return await BulkInsertWithConnectionAsync(connection, schemaName, tableName, columns, rows, cancellationToken);
    }
    
    /// <summary>
    /// Connection string'e timeout parametreleri ekler (sınırsız timeout)
    /// </summary>
    private static string AddTimeoutToConnectionString(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        builder.CommandTimeout = 0; // Sınırsız command timeout
        builder.Timeout = 0; // Sınırsız connection timeout
        return builder.ConnectionString;
    }
    
    /// <summary>
    /// PostgreSQL connection açar (büyük veri için connection reuse)
    /// </summary>
    public async Task<object> OpenConnectionAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
    
    /// <summary>
    /// BÜYÜK VERİ İÇİN: Açık connection üzerinden bulk insert
    /// Her batch için connection açma/kapama overhead'ı yok
    /// </summary>
    public async Task<int> BulkInsertWithConnectionAsync(
        object connectionObj,
        string schemaName,
        string tableName,
        List<ColumnInfo> columns,
        IEnumerable<Dictionary<string, object?>> rows,
        CancellationToken cancellationToken = default)
    {
        var connection = (NpgsqlConnection)connectionObj;
        
        // Connection kapalıysa veya bozuksa yeniden aç
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }
        
        var safeSchemaName = schemaName.ToLowerInvariant();
        var safeTableName = tableName.ToLowerInvariant();
        
        // COPY komutu için kolon listesi
        var columnNames = columns.Select(c => $@"""{c.Name.ToLowerInvariant()}""").ToList();
        var copyCommand = $@"COPY ""{safeSchemaName}"".""{safeTableName}"" ({string.Join(", ", columnNames)}) FROM STDIN (FORMAT BINARY)";
        
        var rowCount = 0;
        
        // ÖNEMLİ: BeginBinaryImportAsync'in transaction davranışı:
        // - Eğer connection üzerinde transaction YOKSA: Otomatik transaction başlatır ve CompleteAsync commit eder
        // - Eğer connection üzerinde transaction VARSA: Mevcut transaction'ı kullanır ve CompleteAsync commit ETMEZ
        // 
        // Bizim durumumuz: Her batch için ayrı transaction istiyoruz ki bir batch başarısız olursa diğerleri etkilenmesin
        // Bu yüzden önce transaction başlatıyoruz, BeginBinaryImportAsync mevcut transaction'ı kullanır
        // CompleteAsync sadece COPY'i tamamlar, transaction'ı commit ETMEZ - biz commit etmeliyiz
        
        // Her batch için yeni transaction başlat
        // Bu sayede her batch bağımsız olarak commit edilir ve bir batch başarısız olursa diğerleri etkilenmez
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        
        try
        {
            // BeginBinaryImportAsync mevcut transaction'ı kullanır
            await using var writer = await connection.BeginBinaryImportAsync(copyCommand, cancellationToken);
            
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                
                await writer.StartRowAsync(cancellationToken);
                
                foreach (var column in columns)
                {
                    var value = row.TryGetValue(column.Name, out var v) ? v : null;
                    
                    if (value == null || value == DBNull.Value)
                    {
                        await writer.WriteNullAsync(cancellationToken);
                    }
                    else
                    {
                        await WriteValueAsync(writer, value, column.PostgresType, cancellationToken);
                    }
                }
                
                rowCount++;
            }
            
            // COPY işlemini tamamla
            // CompleteAsync transaction'ı commit ETMEZ (çünkü mevcut transaction kullanıldı), sadece COPY'i tamamlar
            await writer.CompleteAsync(cancellationToken);
            
            // Transaction'ı commit et - VERİLERİ KALICI HALE GETİR
            // Bu çok önemli: Her batch bağımsız olarak commit edilmeli
            await transaction.CommitAsync(cancellationToken);
            
            return rowCount;
        }
        catch
        {
            // Hata durumunda rollback yap
            try
            {
                await transaction.RollbackAsync(cancellationToken);
            }
            catch
            {
                // Rollback hatası görmezden gel (transaction zaten rollback olmuş olabilir)
            }
            throw;
        }
    }

    private async Task WriteValueAsync(NpgsqlBinaryImporter writer, object value, string postgresType, CancellationToken cancellationToken)
    {
        var normalizedType = postgresType.ToUpperInvariant().Split('(')[0].Trim();
        
        switch (normalizedType)
        {
            case "SMALLINT":
                await writer.WriteAsync(Convert.ToInt16(value), NpgsqlDbType.Smallint, cancellationToken);
                break;
            case "INTEGER":
            case "INT":
                await writer.WriteAsync(Convert.ToInt32(value), NpgsqlDbType.Integer, cancellationToken);
                break;
            case "BIGINT":
                await writer.WriteAsync(Convert.ToInt64(value), NpgsqlDbType.Bigint, cancellationToken);
                break;
            case "NUMERIC":
            case "DECIMAL":
                await writer.WriteAsync(Convert.ToDecimal(value), NpgsqlDbType.Numeric, cancellationToken);
                break;
            case "REAL":
                await writer.WriteAsync(Convert.ToSingle(value), NpgsqlDbType.Real, cancellationToken);
                break;
            case "DOUBLE PRECISION":
                await writer.WriteAsync(Convert.ToDouble(value), NpgsqlDbType.Double, cancellationToken);
                break;
            case "BOOLEAN":
                await writer.WriteAsync(Convert.ToBoolean(value), NpgsqlDbType.Boolean, cancellationToken);
                break;
            case "TIMESTAMP":
                await writer.WriteAsync(Convert.ToDateTime(value), NpgsqlDbType.Timestamp, cancellationToken);
                break;
            case "TIMESTAMP WITH TIME ZONE":
                await writer.WriteAsync(Convert.ToDateTime(value), NpgsqlDbType.TimestampTz, cancellationToken);
                break;
            case "DATE":
                await writer.WriteAsync(DateOnly.FromDateTime(Convert.ToDateTime(value)), NpgsqlDbType.Date, cancellationToken);
                break;
            case "TIME":
                await writer.WriteAsync(TimeOnly.FromDateTime(Convert.ToDateTime(value)), NpgsqlDbType.Time, cancellationToken);
                break;
            case "BYTEA":
                if (value is byte[] bytes)
                    await writer.WriteAsync(bytes, NpgsqlDbType.Bytea, cancellationToken);
                else
                    await writer.WriteAsync(Convert.FromBase64String(value.ToString()!), NpgsqlDbType.Bytea, cancellationToken);
                break;
            case "UUID":
                await writer.WriteAsync(Guid.Parse(value.ToString()!), NpgsqlDbType.Uuid, cancellationToken);
                break;
            case "JSON":
            case "JSONB":
                await writer.WriteAsync(value.ToString()!, NpgsqlDbType.Jsonb, cancellationToken);
                break;
            case "XML":
                await writer.WriteAsync(value.ToString()!, NpgsqlDbType.Xml, cancellationToken);
                break;
            case "VARCHAR":
            case "CHAR":
            case "TEXT":
            default:
                await writer.WriteAsync(value.ToString()!, NpgsqlDbType.Text, cancellationToken);
                break;
        }
    }

    public async Task CreateIndexAsync(string connectionString, string schemaName, IndexInfo index, CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        
        var safeSchemaName = schemaName.ToLowerInvariant();
        var safeTableName = index.TableName.ToLowerInvariant();
        var safeIndexName = $"idx_{safeTableName}_{string.Join("_", index.Columns.Select(c => c.ToLowerInvariant()))}";
        
        // İsmi 63 karakterle sınırla (PostgreSQL limiti)
        if (safeIndexName.Length > 63)
        {
            safeIndexName = safeIndexName[..60] + "_" + Math.Abs(safeIndexName.GetHashCode() % 100);
        }
        
        var uniqueStr = index.IsUnique ? "UNIQUE " : "";
        var columns = string.Join(", ", index.Columns.Select(c => $@"""{c.ToLowerInvariant()}"""));
        
        var sql = $@"CREATE {uniqueStr}INDEX IF NOT EXISTS ""{safeIndexName}"" ON ""{safeSchemaName}"".""{safeTableName}"" ({columns})";
        
        await using var command = new NpgsqlCommand(sql, connection);
        command.CommandTimeout = 0; // Sınırsız timeout - büyük veri için
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task CreateConstraintAsync(string connectionString, string schemaName, ConstraintInfo constraint, CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        
        var safeSchemaName = schemaName.ToLowerInvariant();
        var safeTableName = constraint.TableName.ToLowerInvariant();
        var safeConstraintName = constraint.ConstraintName.ToLowerInvariant();
        
        // İsmi 63 karakterle sınırla
        if (safeConstraintName.Length > 63)
        {
            safeConstraintName = safeConstraintName[..60] + "_" + Math.Abs(safeConstraintName.GetHashCode() % 100);
        }
        
        string sql;
        
        switch (constraint.Type)
        {
            case ConstraintType.PrimaryKey:
                var pkColumns = string.Join(", ", constraint.Columns.Select(c => $@"""{c.ToLowerInvariant()}"""));
                sql = $@"ALTER TABLE ""{safeSchemaName}"".""{safeTableName}"" ADD CONSTRAINT ""{safeConstraintName}"" PRIMARY KEY ({pkColumns})";
                break;
                
            case ConstraintType.Unique:
                var uqColumns = string.Join(", ", constraint.Columns.Select(c => $@"""{c.ToLowerInvariant()}"""));
                sql = $@"ALTER TABLE ""{safeSchemaName}"".""{safeTableName}"" ADD CONSTRAINT ""{safeConstraintName}"" UNIQUE ({uqColumns})";
                break;
                
            case ConstraintType.ForeignKey:
                var fkColumns = string.Join(", ", constraint.Columns.Select(c => $@"""{c.ToLowerInvariant()}"""));
                var refTable = constraint.ReferencedTable?.ToLowerInvariant() ?? "";
                var refColumns = string.Join(", ", constraint.ReferencedColumns.Select(c => $@"""{c.ToLowerInvariant()}"""));
                sql = $@"ALTER TABLE ""{safeSchemaName}"".""{safeTableName}"" ADD CONSTRAINT ""{safeConstraintName}"" 
                        FOREIGN KEY ({fkColumns}) REFERENCES ""{safeSchemaName}"".""{refTable}"" ({refColumns})";
                break;
                
            case ConstraintType.Check:
                // Oracle check clause'u PostgreSQL formatına dönüştür
                var checkClause = ConvertCheckClause(constraint.CheckClause ?? "");
                sql = $@"ALTER TABLE ""{safeSchemaName}"".""{safeTableName}"" ADD CONSTRAINT ""{safeConstraintName}"" CHECK ({checkClause})";
                break;
                
            default:
                return;
        }
        
        try
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.CommandTimeout = 0; // Sınırsız timeout
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == "42710") // duplicate_object
        {
            // Constraint zaten var, devam et
        }
    }

    private static string ConvertCheckClause(string oracleCheckClause)
    {
        // Basit dönüşümler
        var result = oracleCheckClause
            .Replace("\"", "")  // Çift tırnakları kaldır
            .Replace("IS NOT NULL", "IS NOT NULL")  // Aynı kalır
            .ToLowerInvariant();
        
        return result;
    }

    public async Task CreateSequenceAsync(string connectionString, string schemaName, SequenceInfo sequence, CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        
        var safeSchemaName = schemaName.ToLowerInvariant();
        var safeSequenceName = sequence.SequenceName.ToLowerInvariant();
        
        var cycleStr = sequence.IsCyclic ? "CYCLE" : "NO CYCLE";
        
        var sql = $@"
            CREATE SEQUENCE IF NOT EXISTS ""{safeSchemaName}"".""{safeSequenceName}""
            START WITH {sequence.CurrentValue}
            INCREMENT BY {sequence.IncrementBy}
            MINVALUE {sequence.MinValue}
            MAXVALUE {Math.Min(sequence.MaxValue, 9223372036854775807)}
            {cycleStr}";
        
        await using var command = new NpgsqlCommand(sql, connection);
        command.CommandTimeout = 0; // Sınırsız timeout
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> TableExistsAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        
        var safeSchemaName = schemaName.ToLowerInvariant();
        var safeTableName = tableName.ToLowerInvariant();
        
        await using var command = new NpgsqlCommand(@"
            SELECT EXISTS (
                SELECT 1 FROM information_schema.tables 
                WHERE table_schema = @schema AND table_name = @table
            )", connection);
        
        command.CommandTimeout = 0; // Sınırsız timeout
        command.Parameters.AddWithValue("schema", safeSchemaName);
        command.Parameters.AddWithValue("table", safeTableName);
        
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is bool exists && exists;
    }

    public async Task ExecuteDdlAsync(string connectionString, string ddl, CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = new NpgsqlCommand(ddl, connection);
        command.CommandTimeout = 0; // Sınırsız timeout - büyük veri için
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
    
    /// <summary>
    /// Partitioned tablo oluşturur (ana tablo - PostgreSQL PARTITION BY ile)
    /// </summary>
    public async Task CreatePartitionedTableAsync(
        string connectionString, 
        string schemaName, 
        string tableName, 
        List<ColumnInfo> columns,
        string partitionType,
        List<string> partitionKeyColumns,
        CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        
        var safeSchemaName = schemaName.ToLowerInvariant();
        var safeTableName = tableName.ToLowerInvariant();
        
        var sb = new StringBuilder();
        sb.AppendLine($@"CREATE TABLE IF NOT EXISTS ""{safeSchemaName}"".""{safeTableName}"" (");
        
        var columnDefs = new List<string>();
        
        foreach (var column in columns)
        {
            var safeColumnName = column.Name.ToLowerInvariant();
            var nullableStr = column.IsNullable ? "" : " NOT NULL";
            columnDefs.Add($@"    ""{safeColumnName}"" {column.PostgresType}{nullableStr}");
        }
        
        sb.AppendLine(string.Join(",\n", columnDefs));
        sb.Append(")");
        
        // Partition tipi dönüştür (Oracle -> PostgreSQL)
        var pgPartitionType = partitionType.ToUpperInvariant() switch
        {
            "RANGE" => "RANGE",
            "LIST" => "LIST",
            "HASH" => "HASH",
            _ => "RANGE" // Varsayılan
        };
        
        // Partition key kolonları
        var keyColumns = string.Join(", ", partitionKeyColumns.Select(c => $@"""{c.ToLowerInvariant()}"""));
        sb.Append($" PARTITION BY {pgPartitionType} ({keyColumns})");
        
        await using var command = new NpgsqlCommand(sb.ToString(), connection);
        command.CommandTimeout = 0; // Sınırsız timeout
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
    
    /// <summary>
    /// Partition (child table) oluşturur
    /// </summary>
    public async Task CreatePartitionAsync(
        string connectionString,
        string schemaName,
        string tableName,
        string partitionName,
        string partitionType,
        string? fromValue,
        string? toValue,
        CancellationToken cancellationToken = default)
    {
        var connectionStringWithTimeout = AddTimeoutToConnectionString(connectionString);
        await using var connection = new NpgsqlConnection(connectionStringWithTimeout);
        await connection.OpenAsync(cancellationToken);
        
        var safeSchemaName = schemaName.ToLowerInvariant();
        var safeTableName = tableName.ToLowerInvariant();
        var safePartitionName = partitionName.ToLowerInvariant();
        
        // Child tablo adı: tablename_partitionname
        var childTableName = $"{safeTableName}_{safePartitionName}";
        if (childTableName.Length > 63)
        {
            childTableName = childTableName[..60] + "_" + Math.Abs(childTableName.GetHashCode() % 100);
        }
        
        string sql;
        
        switch (partitionType.ToUpperInvariant())
        {
            case "RANGE":
                // RANGE partition: FOR VALUES FROM (x) TO (y)
                sql = $@"CREATE TABLE IF NOT EXISTS ""{safeSchemaName}"".""{childTableName}"" 
                         PARTITION OF ""{safeSchemaName}"".""{safeTableName}"" 
                         FOR VALUES FROM ({fromValue ?? "MINVALUE"}) TO ({toValue ?? "MAXVALUE"})";
                break;
                
            case "LIST":
                // LIST partition: FOR VALUES IN (x, y, z)
                sql = $@"CREATE TABLE IF NOT EXISTS ""{safeSchemaName}"".""{childTableName}"" 
                         PARTITION OF ""{safeSchemaName}"".""{safeTableName}"" 
                         FOR VALUES IN ({fromValue})";
                break;
                
            case "HASH":
                // HASH partition: FOR VALUES WITH (MODULUS x, REMAINDER y)
                // fromValue = modulus, toValue = remainder
                sql = $@"CREATE TABLE IF NOT EXISTS ""{safeSchemaName}"".""{childTableName}"" 
                         PARTITION OF ""{safeSchemaName}"".""{safeTableName}"" 
                         FOR VALUES WITH (MODULUS {fromValue ?? "1"}, REMAINDER {toValue ?? "0"})";
                break;
                
            default:
                // Default partition (tüm diğer değerler)
                sql = $@"CREATE TABLE IF NOT EXISTS ""{safeSchemaName}"".""{childTableName}"" 
                         PARTITION OF ""{safeSchemaName}"".""{safeTableName}"" 
                         DEFAULT";
                break;
        }
        
        try
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.CommandTimeout = 0; // Sınırsız timeout
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == "42P07") // duplicate_table
        {
            // Partition zaten var, devam et
        }
    }
}

