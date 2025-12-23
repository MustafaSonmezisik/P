using PostOra.Core.Interfaces;

namespace PostOra.Infrastructure.Services;

/// <summary>
/// Oracle'dan PostgreSQL'e veri tipi dönüşümü
/// </summary>
public class TypeConverter : ITypeConverter
{
    /// <summary>
    /// Oracle veri tipini PostgreSQL veri tipine dönüştürür
    /// </summary>
    public string ConvertOracleToPostgres(string oracleType, int? maxLength = null, int? precision = null, int? scale = null)
    {
        // Oracle tipini normalize et (büyük harf, parantez içini temizle)
        var normalizedType = oracleType.ToUpperInvariant().Split('(')[0].Trim();
        
        return normalizedType switch
        {
            // Sayısal tipler
            "NUMBER" => ConvertNumber(precision, scale),
            "FLOAT" => "DOUBLE PRECISION",
            "BINARY_FLOAT" => "REAL",
            "BINARY_DOUBLE" => "DOUBLE PRECISION",
            "INTEGER" or "INT" => "INTEGER",
            "SMALLINT" => "SMALLINT",
            
            // Karakter tipleri
            "VARCHAR2" or "VARCHAR" => maxLength.HasValue ? $"VARCHAR({maxLength})" : "TEXT",
            "NVARCHAR2" or "NVARCHAR" => maxLength.HasValue ? $"VARCHAR({maxLength})" : "TEXT",
            "CHAR" => maxLength.HasValue ? $"CHAR({maxLength})" : "CHAR(1)",
            "NCHAR" => maxLength.HasValue ? $"CHAR({maxLength})" : "CHAR(1)",
            "CLOB" or "NCLOB" or "LONG" => "TEXT",
            
            // Tarih/Zaman tipleri
            "DATE" => "TIMESTAMP",
            "TIMESTAMP" => "TIMESTAMP",
            "TIMESTAMP WITH TIME ZONE" => "TIMESTAMP WITH TIME ZONE",
            "TIMESTAMP WITH LOCAL TIME ZONE" => "TIMESTAMP WITH TIME ZONE",
            "INTERVAL YEAR TO MONTH" => "INTERVAL",
            "INTERVAL DAY TO SECOND" => "INTERVAL",
            
            // Binary tipler
            "BLOB" => "BYTEA",
            "RAW" => "BYTEA",
            "LONG RAW" => "BYTEA",
            "BFILE" => "TEXT", // Dosya yolu olarak saklanır
            
            // Diğer tipler
            "ROWID" or "UROWID" => "VARCHAR(18)",
            "XMLTYPE" => "XML",
            "SDO_GEOMETRY" => "GEOMETRY", // PostGIS gerektirir
            "BOOLEAN" => "BOOLEAN",
            
            // Varsayılan
            _ => "TEXT"
        };
    }
    
    /// <summary>
    /// Oracle NUMBER tipini PostgreSQL'e dönüştürür
    /// </summary>
    private static string ConvertNumber(int? precision, int? scale)
    {
        // NUMBER (precision ve scale belirtilmemiş)
        if (!precision.HasValue && !scale.HasValue)
            return "NUMERIC";
            
        // NUMBER(p) - tam sayı
        if (precision.HasValue && (!scale.HasValue || scale == 0))
        {
            return precision.Value switch
            {
                <= 4 => "SMALLINT",
                <= 9 => "INTEGER",
                <= 18 => "BIGINT",
                _ => $"NUMERIC({precision})"
            };
        }
        
        // NUMBER(p, s) - ondalıklı sayı
        if (precision.HasValue && scale.HasValue)
        {
            return $"NUMERIC({precision},{scale})";
        }
        
        return "NUMERIC";
    }
    
    /// <summary>
    /// Oracle değerini PostgreSQL için uygun formata dönüştürür
    /// </summary>
    public object? ConvertValue(object? value, string oracleType, string postgresType)
    {
        if (value == null || value == DBNull.Value)
            return null;
            
        var normalizedOracleType = oracleType.ToUpperInvariant().Split('(')[0].Trim();
        
        return normalizedOracleType switch
        {
            // Oracle'ın CLOB'u string olarak döner
            "CLOB" or "NCLOB" => value.ToString(),
            
            // Oracle DATE ve TIMESTAMP
            "DATE" or "TIMESTAMP" => value switch
            {
                DateTime dt => dt,
                string s => DateTime.Parse(s),
                _ => value
            },
            
            // BLOB/RAW binary olarak döner
            "BLOB" or "RAW" or "LONG RAW" => value switch
            {
                byte[] bytes => bytes,
                _ => value
            },
            
            // NUMBER tipi
            "NUMBER" => ConvertNumericValue(value, postgresType),
            
            // Boolean simülasyonu (Oracle'da native boolean yok, genelde NUMBER(1) veya CHAR(1))
            _ when postgresType == "BOOLEAN" => ConvertToBoolean(value),
            
            // Diğer durumlar
            _ => value
        };
    }
    
    private static object? ConvertNumericValue(object value, string postgresType)
    {
        if (postgresType.StartsWith("SMALLINT", StringComparison.OrdinalIgnoreCase))
            return Convert.ToInt16(value);
        if (postgresType.StartsWith("INTEGER", StringComparison.OrdinalIgnoreCase))
            return Convert.ToInt32(value);
        if (postgresType.StartsWith("BIGINT", StringComparison.OrdinalIgnoreCase))
            return Convert.ToInt64(value);
        if (postgresType.StartsWith("NUMERIC", StringComparison.OrdinalIgnoreCase) ||
            postgresType.StartsWith("DECIMAL", StringComparison.OrdinalIgnoreCase))
            return Convert.ToDecimal(value);
        if (postgresType.StartsWith("REAL", StringComparison.OrdinalIgnoreCase))
            return Convert.ToSingle(value);
        if (postgresType.StartsWith("DOUBLE", StringComparison.OrdinalIgnoreCase))
            return Convert.ToDouble(value);
            
        return value;
    }
    
    private static bool ConvertToBoolean(object value)
    {
        return value switch
        {
            bool b => b,
            int i => i != 0,
            long l => l != 0,
            decimal d => d != 0,
            string s => s.Equals("Y", StringComparison.OrdinalIgnoreCase) ||
                       s.Equals("YES", StringComparison.OrdinalIgnoreCase) ||
                       s.Equals("TRUE", StringComparison.OrdinalIgnoreCase) ||
                       s.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                       s.Equals("T", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }
}

