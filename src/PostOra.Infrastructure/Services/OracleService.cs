using System.Data;
using System.Runtime.CompilerServices;
using Oracle.ManagedDataAccess.Client;
using PostOra.Core.Entities;
using PostOra.Core.Interfaces;

namespace PostOra.Infrastructure.Services;

/// <summary>
/// Oracle veritabanı işlemleri
/// </summary>
public class OracleService : IOracleService
{
    private readonly ITypeConverter _typeConverter;

    public OracleService(ITypeConverter typeConverter)
    {
        _typeConverter = typeConverter;
    }

    public async Task<bool> TestConnectionAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new OracleConnection(connectionString);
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
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT banner FROM v$version WHERE ROWNUM = 1";
        
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result?.ToString() ?? "Unknown";
    }

    public async Task<List<string>> GetSchemasAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        var schemas = new List<string>();
        
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT DISTINCT owner 
            FROM all_tables 
            WHERE owner NOT IN ('SYS','SYSTEM','DBSNMP','OUTLN','ORACLE_OCM','APPQOSSYS',
                               'WMSYS','XDB','CTXSYS','ANONYMOUS','MDSYS','OLAPSYS','ORDDATA','ORDPLUGINS',
                               'ORDSYS','SI_INFORMTN_SCHEMA','SYSMAN','EXFSYS','OWBSYS','OWBSYS_AUDIT')
            ORDER BY owner";
        
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            schemas.Add(reader.GetString(0));
        }
        
        return schemas;
    }

    public async Task<List<TableMigrationInfo>> GetTablesAsync(string connectionString, string? schemaName = null, CancellationToken cancellationToken = default)
    {
        var tables = new List<TableMigrationInfo>();
        
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        var whereClause = string.IsNullOrEmpty(schemaName) 
            ? "WHERE owner NOT IN ('SYS','SYSTEM','DBSNMP','OUTLN','ORACLE_OCM','APPQOSSYS','WMSYS','XDB','CTXSYS','ANONYMOUS','MDSYS','OLAPSYS','ORDDATA','ORDPLUGINS','ORDSYS','SI_INFORMTN_SCHEMA','SYSMAN','EXFSYS','OWBSYS','OWBSYS_AUDIT')"
            : $"WHERE owner = '{schemaName}'";
        
        await using var command = connection.CreateCommand();
        command.CommandText = $@"
            SELECT 
                owner,
                table_name
            FROM all_tables
            {whereClause}
            ORDER BY owner, table_name";
        
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tables.Add(new TableMigrationInfo
            {
                SchemaName = reader["OWNER"]?.ToString() ?? "",
                TableName = reader["TABLE_NAME"]?.ToString() ?? "",
                RowCount = 0, // Satır sayısı tablo seçildiğinde hesaplanacak
                SizeInBytes = 0
            });
        }
        
        return tables;
    }

    public async Task<List<ColumnInfo>> GetColumnsAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default)
    {
        var columns = new List<ColumnInfo>();
        
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT 
                c.column_name,
                c.data_type,
                c.nullable,
                c.data_length,
                c.data_precision,
                c.data_scale,
                CASE WHEN pk.column_name IS NOT NULL THEN 1 ELSE 0 END as is_pk
            FROM all_tab_columns c
            LEFT JOIN (
                SELECT acc.owner, acc.table_name, acc.column_name
                FROM all_cons_columns acc
                JOIN all_constraints ac ON acc.constraint_name = ac.constraint_name 
                    AND acc.owner = ac.owner
                WHERE ac.constraint_type = 'P'
            ) pk ON c.owner = pk.owner AND c.table_name = pk.table_name AND c.column_name = pk.column_name
            WHERE c.owner = :p_schema AND c.table_name = :p_table
            ORDER BY c.column_id";
        
        command.Parameters.Add(new OracleParameter("p_schema", schemaName));
        command.Parameters.Add(new OracleParameter("p_table", tableName));
        
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var oracleType = reader.GetString(1);
            var maxLength = reader.IsDBNull(3) ? (int?)null : reader.GetInt32(3);
            var precision = reader.IsDBNull(4) ? (int?)null : reader.GetInt32(4);
            var scale = reader.IsDBNull(5) ? (int?)null : reader.GetInt32(5);
            
            columns.Add(new ColumnInfo
            {
                Name = reader.GetString(0),
                OracleType = oracleType,
                PostgresType = _typeConverter.ConvertOracleToPostgres(oracleType, maxLength, precision, scale),
                IsNullable = reader.GetString(2) == "Y",
                MaxLength = maxLength,
                Precision = precision,
                Scale = scale,
                IsPrimaryKey = reader.GetInt32(6) == 1
            });
        }
        
        return columns;
    }

    public async IAsyncEnumerable<Dictionary<string, object?>> ReadDataAsync(
        string connectionString,
        string schemaName,
        string tableName,
        int batchSize,
        long offset = 0,
        string? primaryKeyColumn = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        // Büyük veri setleri için ROWNUM veya ROW_NUMBER kullan
        var orderBy = string.IsNullOrEmpty(primaryKeyColumn) ? "ROWID" : primaryKeyColumn;
        
        var currentOffset = offset;
        var hasMoreData = true;
        string[]? columnNames = null;
        
        while (hasMoreData && !cancellationToken.IsCancellationRequested)
        {
            await using var command = connection.CreateCommand();
            command.BindByName = true;
            command.CommandText = $@"
                SELECT * FROM (
                    SELECT t.*, ROW_NUMBER() OVER (ORDER BY {orderBy}) as rn
                    FROM ""{schemaName}"".""{tableName}"" t
                ) WHERE rn > :p_offset AND rn <= :p_end";
            
            command.Parameters.Add(new OracleParameter("p_offset", currentOffset));
            command.Parameters.Add(new OracleParameter("p_end", currentOffset + batchSize));
            
            // FetchSize'ı artır - büyük veri için önemli
            command.FetchSize = batchSize * 1024;
            
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);
            
            // Kolon isimlerini ilk seferde al
            if (columnNames == null)
            {
                var columnCount = reader.FieldCount - 1; // rn kolonunu hariç tut
                columnNames = new string[columnCount];
                for (int i = 0; i < columnCount; i++)
                {
                    columnNames[i] = reader.GetName(i);
                }
            }
            
            var rowsInBatch = 0;
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new Dictionary<string, object?>(columnNames.Length);
                for (int i = 0; i < columnNames.Length; i++)
                {
                    row[columnNames[i]] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }
                yield return row;
                rowsInBatch++;
            }
            
            // Eğer bu batch'te batchSize'dan az satır geldiyse, daha fazla veri yok
            hasMoreData = rowsInBatch >= batchSize;
            currentOffset += rowsInBatch;
        }
    }

    public async Task<long> GetRowCountAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        // Doğrudan COUNT(*) ile gerçek satır sayısını al
        command.CommandText = $@"SELECT COUNT(*) FROM ""{schemaName}"".""{tableName}""";
        
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result != null ? Convert.ToInt64(result) : 0;
    }

    public async Task<string?> GetPrimaryKeyTypeAsync(string connectionString, string schemaName, string tableName, string primaryKeyColumn, CancellationToken cancellationToken = default)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        command.BindByName = true;
        command.CommandText = @"
            SELECT data_type 
            FROM all_tab_columns 
            WHERE owner = :p_schema 
              AND table_name = :p_table 
              AND column_name = :p_column";
        
        command.Parameters.Add(new OracleParameter("p_schema", schemaName));
        command.Parameters.Add(new OracleParameter("p_table", tableName));
        command.Parameters.Add(new OracleParameter("p_column", primaryKeyColumn));
        
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result?.ToString();
    }

    /// <summary>
    /// BÜYÜK VERİ İÇİN: Primary key cursor bazlı okuma
    /// Numeric primary key'ler için range-based yaklaşım (ORDER BY'dan 10-100x daha hızlı)
    /// String primary key'ler için ORDER BY kullanır (index varsa hızlı)
    /// </summary>
    public async IAsyncEnumerable<(Dictionary<string, object?> Row, string? LastKeyValue)> ReadDataWithCursorAsync(
        string connectionString,
        string schemaName,
        string tableName,
        int batchSize,
        string primaryKeyColumn,
        string primaryKeyType,
        string? lastKeyValue = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        var hasMoreData = true;
        var currentLastKey = lastKeyValue;
        string[]? columnNames = null;
        int pkColumnIndex = -1;
        
        // Primary key tipi için karşılaştırma operatörü ve değer formatı
        var isNumeric = primaryKeyType.StartsWith("NUMBER", StringComparison.OrdinalIgnoreCase) ||
                        primaryKeyType.StartsWith("INTEGER", StringComparison.OrdinalIgnoreCase) ||
                        primaryKeyType.StartsWith("DECIMAL", StringComparison.OrdinalIgnoreCase);
        
        // NUMERIC PRIMARY KEY İÇİN: Min/Max değerlerini al (MUTLAKA hesapla, ORDER BY kullanma!)
        decimal? minValue = null;
        decimal? maxValue = null;
        bool minMaxCalculated = false;
        
        // Numeric primary key varsa, mutlaka min/max hesapla (ORDER BY'dan kaçınmak için)
        if (isNumeric)
        {
            // Min/Max değerlerini al - bu sadece bir kere yapılır ve çok hızlıdır
            await using var minMaxCommand = connection.CreateCommand();
            minMaxCommand.BindByName = true;
            minMaxCommand.CommandTimeout = 0;
            minMaxCommand.CommandText = $@"
                SELECT 
                    MIN(""{primaryKeyColumn}""),
                    MAX(""{primaryKeyColumn}"")
                FROM ""{schemaName}"".""{tableName}""";
            
            await using var minMaxReader = await minMaxCommand.ExecuteReaderAsync(cancellationToken);
            if (await minMaxReader.ReadAsync(cancellationToken))
            {
                if (!minMaxReader.IsDBNull(0) && !minMaxReader.IsDBNull(1))
                {
                    minValue = minMaxReader.GetDecimal(0);
                    maxValue = minMaxReader.GetDecimal(1);
                    minMaxCalculated = true;
                    // Eğer lastKeyValue yoksa, min'den başla
                    if (string.IsNullOrEmpty(currentLastKey))
                    {
                        currentLastKey = minValue.Value.ToString();
                    }
                }
            }
        }
        
        while (hasMoreData && !cancellationToken.IsCancellationRequested)
        {
            await using var command = connection.CreateCommand();
            command.BindByName = true;
            command.FetchSize = batchSize * 1024; // Buffer optimizasyonu
            command.CommandTimeout = 0; // Sınırsız timeout - büyük veri için
            
            // NUMERIC PRIMARY KEY İÇİN: Range-based query (ORDER BY YOK, çok daha hızlı!)
            if (isNumeric && minMaxCalculated && minValue.HasValue && maxValue.HasValue)
            {
                // Range-based: currentLastKey ile currentLastKey + batchSize arası
                // Bu yaklaşım ORDER BY'dan çok daha hızlıdır çünkü index kullanır
                var currentKey = Convert.ToDecimal(currentLastKey);
                var nextKey = currentKey + batchSize;
                
                // Max değerini aşmamak için kontrol et
                // <= kullanarak son değeri de dahil et (inclusive için +1)
                if (nextKey > maxValue.Value)
                {
                    nextKey = maxValue.Value + 1; // Inclusive için +1
                }
                
                // Range-based query - ORDER BY YOK (büyük veride çok yavaş!)
                // Index kullanarak direkt range'i tarar, sorting yapmaz - çok daha hızlı
                command.CommandText = $@"
                    SELECT * FROM ""{schemaName}"".""{tableName}""
                    WHERE ""{primaryKeyColumn}"" >= :p_start_key 
                      AND ""{primaryKeyColumn}"" < :p_end_key";
                
                command.Parameters.Add(new OracleParameter("p_start_key", currentKey));
                command.Parameters.Add(new OracleParameter("p_end_key", nextKey));
            }
            // STRING PRIMARY KEY: ORDER BY kullan (numeric değilse)
            else if (!isNumeric && string.IsNullOrEmpty(currentLastKey))
            {
                // İlk batch - tüm veriden başla (STRING primary key için)
                command.CommandText = $@"
                    SELECT * FROM ""{schemaName}"".""{tableName}""
                    ORDER BY ""{primaryKeyColumn}""
                    FETCH FIRST :p_batch_size ROWS ONLY";
                command.Parameters.Add(new OracleParameter("p_batch_size", batchSize));
            }
            else if (!isNumeric)
            {
                // Sonraki batch'ler - son key'den devam et (STRING primary key için)
                command.CommandText = $@"
                    SELECT * FROM ""{schemaName}"".""{tableName}""
                    WHERE ""{primaryKeyColumn}"" > :p_last_key
                    ORDER BY ""{primaryKeyColumn}""
                    FETCH FIRST :p_batch_size ROWS ONLY";
                
                command.Parameters.Add(new OracleParameter("p_last_key", currentLastKey));
                command.Parameters.Add(new OracleParameter("p_batch_size", batchSize));
            }
            else
            {
                // Numeric ama min/max hesaplanamadı - fallback olarak ORDER BY kullan
                // (Bu durum normalde olmamalı ama güvenlik için)
                if (string.IsNullOrEmpty(currentLastKey))
                {
                    command.CommandText = $@"
                        SELECT * FROM ""{schemaName}"".""{tableName}""
                        ORDER BY ""{primaryKeyColumn}""
                        FETCH FIRST :p_batch_size ROWS ONLY";
                    command.Parameters.Add(new OracleParameter("p_batch_size", batchSize));
                }
                else
                {
                    command.CommandText = $@"
                        SELECT * FROM ""{schemaName}"".""{tableName}""
                        WHERE ""{primaryKeyColumn}"" > :p_last_key
                        ORDER BY ""{primaryKeyColumn}""
                        FETCH FIRST :p_batch_size ROWS ONLY";
                    
                    command.Parameters.Add(new OracleParameter("p_last_key", Convert.ToDecimal(currentLastKey)));
                    command.Parameters.Add(new OracleParameter("p_batch_size", batchSize));
                }
            }
            
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);
            
            // İlk seferde kolon isimlerini ve PK indeksini bul
            if (columnNames == null)
            {
                var columnCount = reader.FieldCount;
                columnNames = new string[columnCount];
                for (int i = 0; i < columnCount; i++)
                {
                    columnNames[i] = reader.GetName(i);
                    if (columnNames[i].Equals(primaryKeyColumn, StringComparison.OrdinalIgnoreCase))
                    {
                        pkColumnIndex = i;
                    }
                }
            }
            
            var rowsInBatch = 0;
            var isRangeBased = isNumeric && minMaxCalculated && minValue.HasValue && maxValue.HasValue;
            decimal? rangeEndKey = null; // Range-based query için end key'i sakla
            
            // Range-based query için end key'i hesapla
            if (isRangeBased)
            {
                var currentKey = Convert.ToDecimal(currentLastKey);
                var nextKey = currentKey + batchSize;
                if (nextKey > maxValue!.Value)
                {
                    rangeEndKey = maxValue.Value + 1; // Inclusive için +1
                }
                else
                {
                    rangeEndKey = nextKey;
                }
            }
            
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new Dictionary<string, object?>(columnNames.Length);
                for (int i = 0; i < columnNames.Length; i++)
                {
                    row[columnNames[i]] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }
                
                // Son primary key değerini sakla
                if (pkColumnIndex >= 0 && !reader.IsDBNull(pkColumnIndex))
                {
                    currentLastKey = reader.GetValue(pkColumnIndex).ToString();
                }
                
                yield return (row, currentLastKey);
                rowsInBatch++;
            }
            
            // NUMERIC RANGE-BASED: Bir sonraki range'e geç
            if (isRangeBased && rangeEndKey.HasValue)
            {
                // Range sonuna ulaştık, bir sonraki range'e geç
                var nextStartKey = rangeEndKey.Value;
                
                // Max değerini aştıysak, tablo bitti
                if (nextStartKey > maxValue!.Value)
                {
                    hasMoreData = false;
                }
                else
                {
                    // Bir sonraki range için currentLastKey'i güncelle
                    currentLastKey = nextStartKey.ToString();
                    hasMoreData = true;
                }
            }
            // ORDER BY YAKLAŞIMI: Eğer batchSize'dan az satır geldiyse, tablo bitti
            else
            {
                hasMoreData = rowsInBatch >= batchSize;
            }
        }
    }

    public async Task<string> GetTableDdlAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT DBMS_METADATA.GET_DDL('TABLE', :p_table, :p_schema) FROM DUAL";
        command.Parameters.Add(new OracleParameter("p_table", tableName));
        command.Parameters.Add(new OracleParameter("p_schema", schemaName));
        
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result?.ToString() ?? string.Empty;
    }

    public async Task<List<IndexInfo>> GetIndexesAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default)
    {
        var indexes = new List<IndexInfo>();
        
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT 
                i.index_name,
                i.uniqueness,
                LISTAGG(ic.column_name, ',') WITHIN GROUP (ORDER BY ic.column_position) as columns,
                CASE WHEN c.constraint_type = 'P' THEN 1 ELSE 0 END as is_pk
            FROM all_indexes i
            JOIN all_ind_columns ic ON i.index_name = ic.index_name AND i.owner = ic.index_owner
            LEFT JOIN all_constraints c ON i.index_name = c.index_name AND i.owner = c.owner AND c.constraint_type = 'P'
            WHERE i.table_owner = :p_schema AND i.table_name = :p_table
            GROUP BY i.index_name, i.uniqueness, c.constraint_type
            ORDER BY i.index_name";
        
        command.Parameters.Add(new OracleParameter("p_schema", schemaName));
        command.Parameters.Add(new OracleParameter("p_table", tableName));
        
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            indexes.Add(new IndexInfo
            {
                IndexName = reader.GetString(0),
                TableName = tableName,
                IsUnique = reader.GetString(1) == "UNIQUE",
                Columns = reader.GetString(2).Split(',').ToList(),
                IsPrimaryKey = reader.GetInt32(3) == 1
            });
        }
        
        return indexes;
    }

    public async Task<List<ConstraintInfo>> GetConstraintsAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default)
    {
        var constraints = new List<ConstraintInfo>();
        
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT 
                c.constraint_name,
                c.constraint_type,
                c.search_condition,
                c.r_owner,
                c.r_constraint_name
            FROM all_constraints c
            WHERE c.owner = :p_schema AND c.table_name = :p_table
            AND c.constraint_type IN ('P', 'U', 'R', 'C')";
        
        command.Parameters.Add(new OracleParameter("p_schema", schemaName));
        command.Parameters.Add(new OracleParameter("p_table", tableName));
        
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var constraintName = reader.GetString(0);
            var constraintType = reader.GetString(1);
            
            var constraint = new ConstraintInfo
            {
                ConstraintName = constraintName,
                TableName = tableName,
                Type = constraintType switch
                {
                    "P" => ConstraintType.PrimaryKey,
                    "U" => ConstraintType.Unique,
                    "R" => ConstraintType.ForeignKey,
                    "C" => ConstraintType.Check,
                    _ => ConstraintType.Check
                },
                CheckClause = reader.IsDBNull(2) ? null : reader.GetString(2)
            };
            
            // Foreign key için referans bilgilerini al
            if (constraintType == "R" && !reader.IsDBNull(3))
            {
                await GetForeignKeyDetailsAsync(connection, constraint, reader.GetString(3), reader.GetString(4), cancellationToken);
            }
            
            // Constraint kolonlarını al
            constraint.Columns = await GetConstraintColumnsAsync(connection, schemaName, constraintName, cancellationToken);
            
            constraints.Add(constraint);
        }
        
        return constraints;
    }

    private async Task GetForeignKeyDetailsAsync(OracleConnection connection, ConstraintInfo constraint, string refOwner, string refConstraintName, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT c.table_name, LISTAGG(cc.column_name, ',') WITHIN GROUP (ORDER BY cc.position)
            FROM all_constraints c
            JOIN all_cons_columns cc ON c.constraint_name = cc.constraint_name AND c.owner = cc.owner
            WHERE c.owner = :p_owner AND c.constraint_name = :p_constraint
            GROUP BY c.table_name";
        
        command.Parameters.Add(new OracleParameter("p_owner", refOwner));
        command.Parameters.Add(new OracleParameter("p_constraint", refConstraintName));
        
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            constraint.ReferencedTable = reader.GetString(0);
            constraint.ReferencedColumns = reader.GetString(1).Split(',').ToList();
        }
    }

    private async Task<List<string>> GetConstraintColumnsAsync(OracleConnection connection, string schemaName, string constraintName, CancellationToken cancellationToken)
    {
        var columns = new List<string>();
        
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT column_name FROM all_cons_columns 
            WHERE owner = :p_schema AND constraint_name = :p_constraint
            ORDER BY position";
        
        command.Parameters.Add(new OracleParameter("p_schema", schemaName));
        command.Parameters.Add(new OracleParameter("p_constraint", constraintName));
        
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(0));
        }
        
        return columns;
    }

    public async Task<List<SequenceInfo>> GetSequencesAsync(string connectionString, string? schemaName = null, CancellationToken cancellationToken = default)
    {
        var sequences = new List<SequenceInfo>();
        
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        var whereClause = string.IsNullOrEmpty(schemaName) 
            ? "WHERE sequence_owner NOT IN ('SYS','SYSTEM')"
            : $"WHERE sequence_owner = '{schemaName}'";
        
        await using var command = connection.CreateCommand();
        command.CommandText = $@"
            SELECT 
                sequence_owner,
                sequence_name,
                min_value,
                max_value,
                increment_by,
                cycle_flag,
                last_number
            FROM all_sequences
            {whereClause}
            ORDER BY sequence_owner, sequence_name";
        
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            sequences.Add(new SequenceInfo
            {
                SchemaName = reader.GetString(0),
                SequenceName = reader.GetString(1),
                MinValue = reader.IsDBNull(2) ? 1 : Convert.ToInt64(reader.GetDecimal(2)),
                MaxValue = reader.IsDBNull(3) ? long.MaxValue : Convert.ToInt64(reader.GetDecimal(3)),
                IncrementBy = reader.IsDBNull(4) ? 1 : Convert.ToInt64(reader.GetDecimal(4)),
                IsCyclic = reader.GetString(5) == "Y",
                CurrentValue = reader.IsDBNull(6) ? 0 : Convert.ToInt64(reader.GetDecimal(6))
            });
        }
        
        return sequences;
    }

    #region Partition Methods
    
    /// <summary>
    /// Tablonun partition'lı olup olmadığını kontrol eder
    /// </summary>
    public async Task<bool> IsTablePartitionedAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        command.BindByName = true;
        command.CommandText = @"
            SELECT partitioned 
            FROM all_tables 
            WHERE owner = :p_schema AND table_name = :p_table";
        
        command.Parameters.Add(new OracleParameter("p_schema", schemaName));
        command.Parameters.Add(new OracleParameter("p_table", tableName));
        
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result?.ToString() == "YES";
    }
    
    /// <summary>
    /// Tablonun partition yapısı bilgisini alır
    /// </summary>
    public async Task<PartitioningInfo?> GetPartitioningInfoAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        // Partition tipi ve subpartition tipi
        await using var command = connection.CreateCommand();
        command.BindByName = true;
        command.CommandText = @"
            SELECT 
                partitioning_type,
                subpartitioning_type,
                partition_count
            FROM all_part_tables 
            WHERE owner = :p_schema AND table_name = :p_table";
        
        command.Parameters.Add(new OracleParameter("p_schema", schemaName));
        command.Parameters.Add(new OracleParameter("p_table", tableName));
        
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null; // Partition bilgisi yok
        }
        
        var info = new PartitioningInfo
        {
            PartitionType = reader.GetString(0),
            SubpartitionType = reader.IsDBNull(1) ? "NONE" : reader.GetString(1),
            PartitionCount = reader.GetInt32(2)
        };
        
        // Partition key kolonlarını al
        await using var keyCommand = connection.CreateCommand();
        keyCommand.BindByName = true;
        keyCommand.CommandText = @"
            SELECT column_name, column_position
            FROM all_part_key_columns 
            WHERE owner = :p_schema AND name = :p_table
            ORDER BY column_position";
        
        keyCommand.Parameters.Add(new OracleParameter("p_schema", schemaName));
        keyCommand.Parameters.Add(new OracleParameter("p_table", tableName));
        
        await using var keyReader = await keyCommand.ExecuteReaderAsync(cancellationToken);
        while (await keyReader.ReadAsync(cancellationToken))
        {
            info.PartitionKeyColumns.Add(keyReader.GetString(0));
        }
        
        // Subpartition key kolonlarını al (varsa)
        if (info.SubpartitionType != "NONE")
        {
            await using var subKeyCommand = connection.CreateCommand();
            subKeyCommand.BindByName = true;
            subKeyCommand.CommandText = @"
                SELECT column_name, column_position
                FROM all_subpart_key_columns 
                WHERE owner = :p_schema AND name = :p_table
                ORDER BY column_position";
            
            subKeyCommand.Parameters.Add(new OracleParameter("p_schema", schemaName));
            subKeyCommand.Parameters.Add(new OracleParameter("p_table", tableName));
            
            await using var subKeyReader = await subKeyCommand.ExecuteReaderAsync(cancellationToken);
            while (await subKeyReader.ReadAsync(cancellationToken))
            {
                info.SubpartitionKeyColumns.Add(subKeyReader.GetString(0));
            }
        }
        
        return info;
    }
    
    /// <summary>
    /// Tablonun partition listesini alır
    /// </summary>
    public async Task<List<PartitionInfo>> GetPartitionsAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default)
    {
        var partitions = new List<PartitionInfo>();
        
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        command.BindByName = true;
        command.CommandText = @"
            SELECT 
                p.partition_name,
                p.high_value,
                p.partition_position,
                p.num_rows
            FROM all_tab_partitions p
            WHERE p.table_owner = :p_schema 
              AND p.table_name = :p_table
            ORDER BY p.partition_position";
        
        command.Parameters.Add(new OracleParameter("p_schema", schemaName));
        command.Parameters.Add(new OracleParameter("p_table", tableName));
        
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            // HIGH_VALUE LONG türünde, özel işlem gerekiyor
            string highValue = "";
            try
            {
                highValue = reader.IsDBNull(1) ? "" : reader.GetString(1);
            }
            catch
            {
                // LONG tipi bazen sorun çıkarır, boş bırak
                highValue = "(değer okunamadı)";
            }
            
            partitions.Add(new PartitionInfo
            {
                PartitionName = reader.GetString(0),
                HighValue = highValue,
                PartitionPosition = reader.GetInt32(2),
                RowCount = reader.IsDBNull(3) ? 0 : Convert.ToInt64(reader.GetDecimal(3)),
                SizeInBytes = 0 // Size ayrı sorgulanabilir
            });
        }
        
        return partitions;
    }
    
    /// <summary>
    /// Partition'ın satır sayısını alır (doğrudan COUNT ile)
    /// </summary>
    public async Task<long> GetPartitionRowCountAsync(string connectionString, string schemaName, string tableName, string partitionName, CancellationToken cancellationToken = default)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        // Partition'dan COUNT almak için PARTITION clause kullanılır
        command.CommandText = $@"SELECT COUNT(*) FROM ""{schemaName}"".""{tableName}"" PARTITION(""{partitionName}"")";
        
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result != null ? Convert.ToInt64(result) : 0;
    }
    
    /// <summary>
    /// Partition'dan veri okur (cursor-based streaming)
    /// </summary>
    public async IAsyncEnumerable<(Dictionary<string, object?> Row, string? LastKeyValue)> ReadPartitionDataWithCursorAsync(
        string connectionString,
        string schemaName,
        string tableName,
        string partitionName,
        int batchSize,
        string primaryKeyColumn,
        string primaryKeyType,
        string? lastKeyValue = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        var hasMoreData = true;
        var currentLastKey = lastKeyValue;
        string[]? columnNames = null;
        int pkColumnIndex = -1;
        
        // Primary key tipi için karşılaştırma operatörü
        var isNumeric = primaryKeyType.StartsWith("NUMBER", StringComparison.OrdinalIgnoreCase) ||
                        primaryKeyType.StartsWith("INTEGER", StringComparison.OrdinalIgnoreCase) ||
                        primaryKeyType.StartsWith("DECIMAL", StringComparison.OrdinalIgnoreCase);
        
        // NUMERIC PRIMARY KEY İÇİN: Min/Max değerlerini al (MUTLAKA hesapla, ORDER BY kullanma!)
        decimal? minValue = null;
        decimal? maxValue = null;
        bool minMaxCalculated = false;
        
        // Numeric primary key varsa, mutlaka min/max hesapla (ORDER BY'dan kaçınmak için)
        if (isNumeric)
        {
            // Min/Max değerlerini al - partition içinden
            await using var minMaxCommand = connection.CreateCommand();
            minMaxCommand.BindByName = true;
            minMaxCommand.CommandTimeout = 0;
            minMaxCommand.CommandText = $@"
                SELECT 
                    MIN(""{primaryKeyColumn}""),
                    MAX(""{primaryKeyColumn}"")
                FROM ""{schemaName}"".""{tableName}"" PARTITION(""{partitionName}"")";
            
            await using var minMaxReader = await minMaxCommand.ExecuteReaderAsync(cancellationToken);
            if (await minMaxReader.ReadAsync(cancellationToken))
            {
                if (!minMaxReader.IsDBNull(0) && !minMaxReader.IsDBNull(1))
                {
                    minValue = minMaxReader.GetDecimal(0);
                    maxValue = minMaxReader.GetDecimal(1);
                    minMaxCalculated = true;
                    // Eğer lastKeyValue yoksa, min'den başla
                    if (string.IsNullOrEmpty(currentLastKey))
                    {
                        currentLastKey = minValue.Value.ToString();
                    }
                }
            }
        }
        
        while (hasMoreData && !cancellationToken.IsCancellationRequested)
        {
            await using var command = connection.CreateCommand();
            command.BindByName = true;
            command.FetchSize = batchSize * 1024;
            command.CommandTimeout = 0; // Sınırsız timeout - büyük veri için
            
            // NUMERIC PRIMARY KEY İÇİN: Range-based query (ORDER BY yok, çok daha hızlı)
            if (isNumeric && minMaxCalculated && minValue.HasValue && maxValue.HasValue)
            {
                var currentKey = Convert.ToDecimal(currentLastKey);
                var nextKey = currentKey + batchSize;
                
                // Max değerini aşmamak için kontrol et (inclusive için +1)
                if (nextKey > maxValue.Value)
                {
                    nextKey = maxValue.Value + 1; // Inclusive için +1
                }
                
                // Range-based query - ORDER BY YOK (büyük veride çok yavaş!)
                // Index kullanarak direkt range'i tarar, sorting yapmaz - çok daha hızlı
                command.CommandText = $@"
                    SELECT * FROM ""{schemaName}"".""{tableName}"" PARTITION(""{partitionName}"")
                    WHERE ""{primaryKeyColumn}"" >= :p_start_key 
                      AND ""{primaryKeyColumn}"" < :p_end_key";
                
                command.Parameters.Add(new OracleParameter("p_start_key", currentKey));
                command.Parameters.Add(new OracleParameter("p_end_key", nextKey));
            }
            // STRING PRIMARY KEY: ORDER BY kullan (numeric değilse)
            else if (!isNumeric && string.IsNullOrEmpty(currentLastKey))
            {
                // İlk batch (STRING primary key için)
                command.CommandText = $@"
                    SELECT * FROM ""{schemaName}"".""{tableName}"" PARTITION(""{partitionName}"")
                    ORDER BY ""{primaryKeyColumn}""
                    FETCH FIRST :p_batch_size ROWS ONLY";
                command.Parameters.Add(new OracleParameter("p_batch_size", batchSize));
            }
            else if (!isNumeric)
            {
                // Sonraki batch'ler (STRING primary key için)
                command.CommandText = $@"
                    SELECT * FROM ""{schemaName}"".""{tableName}"" PARTITION(""{partitionName}"")
                    WHERE ""{primaryKeyColumn}"" > :p_last_key
                    ORDER BY ""{primaryKeyColumn}""
                    FETCH FIRST :p_batch_size ROWS ONLY";
                
                command.Parameters.Add(new OracleParameter("p_last_key", currentLastKey));
                command.Parameters.Add(new OracleParameter("p_batch_size", batchSize));
            }
            else
            {
                // Numeric ama min/max hesaplanamadı - fallback olarak ORDER BY kullan
                // (Bu durum normalde olmamalı ama güvenlik için)
                if (string.IsNullOrEmpty(currentLastKey))
                {
                    command.CommandText = $@"
                        SELECT * FROM ""{schemaName}"".""{tableName}"" PARTITION(""{partitionName}"")
                        ORDER BY ""{primaryKeyColumn}""
                        FETCH FIRST :p_batch_size ROWS ONLY";
                    command.Parameters.Add(new OracleParameter("p_batch_size", batchSize));
                }
                else
                {
                    command.CommandText = $@"
                        SELECT * FROM ""{schemaName}"".""{tableName}"" PARTITION(""{partitionName}"")
                        WHERE ""{primaryKeyColumn}"" > :p_last_key
                        ORDER BY ""{primaryKeyColumn}""
                        FETCH FIRST :p_batch_size ROWS ONLY";
                    
                    command.Parameters.Add(new OracleParameter("p_last_key", Convert.ToDecimal(currentLastKey)));
                    command.Parameters.Add(new OracleParameter("p_batch_size", batchSize));
                }
            }
            
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);
            
            // İlk seferde kolon isimlerini ve PK indeksini bul
            if (columnNames == null)
            {
                var columnCount = reader.FieldCount;
                columnNames = new string[columnCount];
                for (int i = 0; i < columnCount; i++)
                {
                    columnNames[i] = reader.GetName(i);
                    if (columnNames[i].Equals(primaryKeyColumn, StringComparison.OrdinalIgnoreCase))
                    {
                        pkColumnIndex = i;
                    }
                }
            }
            
            var rowsInBatch = 0;
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new Dictionary<string, object?>(columnNames.Length);
                for (int i = 0; i < columnNames.Length; i++)
                {
                    row[columnNames[i]] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }
                
                // Son primary key değerini sakla
                if (pkColumnIndex >= 0 && !reader.IsDBNull(pkColumnIndex))
                {
                    currentLastKey = reader.GetValue(pkColumnIndex).ToString();
                }
                
                yield return (row, currentLastKey);
                rowsInBatch++;
            }
            
            // NUMERIC RANGE-BASED: Bir sonraki range'e geç
            if (isNumeric && minMaxCalculated && minValue.HasValue && maxValue.HasValue)
            {
                var currentKey = Convert.ToDecimal(currentLastKey);
                var nextKey = currentKey + batchSize;
                
                if (nextKey > maxValue.Value)
                {
                    hasMoreData = false;
                }
                else
                {
                    currentLastKey = nextKey.ToString();
                    hasMoreData = true;
                }
            }
            // ORDER BY YAKLAŞIMI: Eğer batchSize'dan az satır geldiyse, tablo bitti
            else
            {
                hasMoreData = rowsInBatch >= batchSize;
            }
        }
    }
    
    #endregion
    
    #region Subpartition Methods
    
    /// <summary>
    /// Tablonun subpartition'lı olup olmadığını kontrol eder (composite partitioning)
    /// </summary>
    public async Task<bool> HasSubpartitionsAsync(string connectionString, string schemaName, string tableName, CancellationToken cancellationToken = default)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        command.BindByName = true;
        command.CommandText = @"
            SELECT COUNT(*) 
            FROM all_tab_subpartitions 
            WHERE table_owner = :p_schema AND table_name = :p_table";
        
        command.Parameters.Add(new OracleParameter("p_schema", schemaName));
        command.Parameters.Add(new OracleParameter("p_table", tableName));
        
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result != null && Convert.ToInt64(result) > 0;
    }
    
    /// <summary>
    /// Partition'ın subpartition listesini alır
    /// </summary>
    public async Task<List<SubpartitionInfo>> GetSubpartitionsAsync(string connectionString, string schemaName, string tableName, string partitionName, CancellationToken cancellationToken = default)
    {
        var subpartitions = new List<SubpartitionInfo>();
        
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        command.BindByName = true;
        command.CommandText = @"
            SELECT 
                sp.subpartition_name,
                sp.partition_name,
                sp.high_value,
                sp.subpartition_position,
                sp.num_rows
            FROM all_tab_subpartitions sp
            WHERE sp.table_owner = :p_schema 
              AND sp.table_name = :p_table
              AND sp.partition_name = :p_partition
            ORDER BY sp.subpartition_position";
        
        command.Parameters.Add(new OracleParameter("p_schema", schemaName));
        command.Parameters.Add(new OracleParameter("p_table", tableName));
        command.Parameters.Add(new OracleParameter("p_partition", partitionName));
        
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            string highValue = "";
            try
            {
                highValue = reader.IsDBNull(2) ? "" : reader.GetString(2);
            }
            catch
            {
                highValue = "(değer okunamadı)";
            }
            
            subpartitions.Add(new SubpartitionInfo
            {
                SubpartitionName = reader.GetString(0),
                PartitionName = reader.GetString(1),
                HighValue = highValue,
                SubpartitionPosition = reader.GetInt32(3),
                RowCount = reader.IsDBNull(4) ? 0 : Convert.ToInt64(reader.GetDecimal(4)),
                SizeInBytes = 0
            });
        }
        
        return subpartitions;
    }
    
    /// <summary>
    /// Subpartition'ın satır sayısını alır
    /// </summary>
    public async Task<long> GetSubpartitionRowCountAsync(string connectionString, string schemaName, string tableName, string subpartitionName, CancellationToken cancellationToken = default)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        await using var command = connection.CreateCommand();
        // Subpartition'dan COUNT almak için SUBPARTITION clause kullanılır
        command.CommandText = $@"SELECT COUNT(*) FROM ""{schemaName}"".""{tableName}"" SUBPARTITION(""{subpartitionName}"")";
        
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result != null ? Convert.ToInt64(result) : 0;
    }
    
    /// <summary>
    /// Subpartition'dan veri okur (cursor-based streaming)
    /// </summary>
    public async IAsyncEnumerable<(Dictionary<string, object?> Row, string? LastKeyValue)> ReadSubpartitionDataWithCursorAsync(
        string connectionString,
        string schemaName,
        string tableName,
        string subpartitionName,
        int batchSize,
        string primaryKeyColumn,
        string primaryKeyType,
        string? lastKeyValue = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        
        var hasMoreData = true;
        var currentLastKey = lastKeyValue;
        string[]? columnNames = null;
        int pkColumnIndex = -1;
        
        var isNumeric = primaryKeyType.StartsWith("NUMBER", StringComparison.OrdinalIgnoreCase) ||
                        primaryKeyType.StartsWith("INTEGER", StringComparison.OrdinalIgnoreCase) ||
                        primaryKeyType.StartsWith("DECIMAL", StringComparison.OrdinalIgnoreCase);
        
        // NUMERIC PRIMARY KEY İÇİN: Min/Max değerlerini al (MUTLAKA hesapla, ORDER BY kullanma!)
        decimal? minValue = null;
        decimal? maxValue = null;
        bool minMaxCalculated = false;
        
        // Numeric primary key varsa, mutlaka min/max hesapla (ORDER BY'dan kaçınmak için)
        if (isNumeric)
        {
            // Min/Max değerlerini al - subpartition içinden
            await using var minMaxCommand = connection.CreateCommand();
            minMaxCommand.BindByName = true;
            minMaxCommand.CommandTimeout = 0;
            minMaxCommand.CommandText = $@"
                SELECT 
                    MIN(""{primaryKeyColumn}""),
                    MAX(""{primaryKeyColumn}"")
                FROM ""{schemaName}"".""{tableName}"" SUBPARTITION(""{subpartitionName}"")";
            
            await using var minMaxReader = await minMaxCommand.ExecuteReaderAsync(cancellationToken);
            if (await minMaxReader.ReadAsync(cancellationToken))
            {
                if (!minMaxReader.IsDBNull(0) && !minMaxReader.IsDBNull(1))
                {
                    minValue = minMaxReader.GetDecimal(0);
                    maxValue = minMaxReader.GetDecimal(1);
                    minMaxCalculated = true;
                    // Eğer lastKeyValue yoksa, min'den başla
                    if (string.IsNullOrEmpty(currentLastKey))
                    {
                        currentLastKey = minValue.Value.ToString();
                    }
                }
            }
        }
        
        while (hasMoreData && !cancellationToken.IsCancellationRequested)
        {
            await using var command = connection.CreateCommand();
            command.BindByName = true;
            command.FetchSize = batchSize * 1024;
            command.CommandTimeout = 0; // Sınırsız timeout - büyük veri için
            
            // NUMERIC PRIMARY KEY İÇİN: Range-based query (ORDER BY yok, çok daha hızlı)
            if (isNumeric && minMaxCalculated && minValue.HasValue && maxValue.HasValue)
            {
                var currentKey = Convert.ToDecimal(currentLastKey);
                var nextKey = currentKey + batchSize;
                
                // Max değerini aşmamak için kontrol et (inclusive için +1)
                if (nextKey > maxValue.Value)
                {
                    nextKey = maxValue.Value + 1; // Inclusive için +1
                }
                
                // Range-based query - ORDER BY YOK (büyük veride çok yavaş!)
                // Index kullanarak direkt range'i tarar, sorting yapmaz - çok daha hızlı
                command.CommandText = $@"
                    SELECT * FROM ""{schemaName}"".""{tableName}"" SUBPARTITION(""{subpartitionName}"")
                    WHERE ""{primaryKeyColumn}"" >= :p_start_key 
                      AND ""{primaryKeyColumn}"" < :p_end_key";
                
                command.Parameters.Add(new OracleParameter("p_start_key", currentKey));
                command.Parameters.Add(new OracleParameter("p_end_key", nextKey));
            }
            // STRING PRIMARY KEY: ORDER BY kullan (numeric değilse)
            else if (!isNumeric && string.IsNullOrEmpty(currentLastKey))
            {
                // İlk batch (STRING primary key için)
                command.CommandText = $@"
                    SELECT * FROM ""{schemaName}"".""{tableName}"" SUBPARTITION(""{subpartitionName}"")
                    ORDER BY ""{primaryKeyColumn}""
                    FETCH FIRST :p_batch_size ROWS ONLY";
                command.Parameters.Add(new OracleParameter("p_batch_size", batchSize));
            }
            else if (!isNumeric)
            {
                // Sonraki batch'ler (STRING primary key için)
                command.CommandText = $@"
                    SELECT * FROM ""{schemaName}"".""{tableName}"" SUBPARTITION(""{subpartitionName}"")
                    WHERE ""{primaryKeyColumn}"" > :p_last_key
                    ORDER BY ""{primaryKeyColumn}""
                    FETCH FIRST :p_batch_size ROWS ONLY";
                
                command.Parameters.Add(new OracleParameter("p_last_key", currentLastKey));
                command.Parameters.Add(new OracleParameter("p_batch_size", batchSize));
            }
            else
            {
                // Numeric ama min/max hesaplanamadı - fallback olarak ORDER BY kullan
                // (Bu durum normalde olmamalı ama güvenlik için)
                if (string.IsNullOrEmpty(currentLastKey))
                {
                    command.CommandText = $@"
                        SELECT * FROM ""{schemaName}"".""{tableName}"" SUBPARTITION(""{subpartitionName}"")
                        ORDER BY ""{primaryKeyColumn}""
                        FETCH FIRST :p_batch_size ROWS ONLY";
                    command.Parameters.Add(new OracleParameter("p_batch_size", batchSize));
                }
                else
                {
                    command.CommandText = $@"
                        SELECT * FROM ""{schemaName}"".""{tableName}"" SUBPARTITION(""{subpartitionName}"")
                        WHERE ""{primaryKeyColumn}"" > :p_last_key
                        ORDER BY ""{primaryKeyColumn}""
                        FETCH FIRST :p_batch_size ROWS ONLY";
                    
                    command.Parameters.Add(new OracleParameter("p_last_key", Convert.ToDecimal(currentLastKey)));
                    command.Parameters.Add(new OracleParameter("p_batch_size", batchSize));
                }
            }
            
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);
            
            if (columnNames == null)
            {
                var columnCount = reader.FieldCount;
                columnNames = new string[columnCount];
                for (int i = 0; i < columnCount; i++)
                {
                    columnNames[i] = reader.GetName(i);
                    if (columnNames[i].Equals(primaryKeyColumn, StringComparison.OrdinalIgnoreCase))
                    {
                        pkColumnIndex = i;
                    }
                }
            }
            
            var rowsInBatch = 0;
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new Dictionary<string, object?>(columnNames.Length);
                for (int i = 0; i < columnNames.Length; i++)
                {
                    row[columnNames[i]] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }
                
                if (pkColumnIndex >= 0 && !reader.IsDBNull(pkColumnIndex))
                {
                    currentLastKey = reader.GetValue(pkColumnIndex).ToString();
                }
                
                yield return (row, currentLastKey);
                rowsInBatch++;
            }
            
            // NUMERIC RANGE-BASED: Bir sonraki range'e geç
            if (isNumeric && minMaxCalculated && minValue.HasValue && maxValue.HasValue)
            {
                var currentKey = Convert.ToDecimal(currentLastKey);
                var nextKey = currentKey + batchSize;
                
                if (nextKey > maxValue.Value)
                {
                    hasMoreData = false;
                }
                else
                {
                    currentLastKey = nextKey.ToString();
                    hasMoreData = true;
                }
            }
            // ORDER BY YAKLAŞIMI: Eğer batchSize'dan az satır geldiyse, tablo bitti
            else
            {
                hasMoreData = rowsInBatch >= batchSize;
            }
        }
    }
    
    #endregion
}

