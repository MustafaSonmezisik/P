using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using PostOra.Core.Entities;
using PostOra.Core.Interfaces;

namespace PostOra.Infrastructure.Services;

/// <summary>
/// JSON dosya tabanlı kalıcı job store
/// Uygulama restart'ında veriler korunur
/// </summary>
public class FileBasedMigrationJobStore : IMigrationJobStore
{
    private readonly ConcurrentDictionary<Guid, MigrationJob> _jobs = new();
    private readonly string _storagePath;
    private readonly object _fileLock = new();
    private readonly JsonSerializerOptions _jsonOptions;

    public FileBasedMigrationJobStore()
    {
        // Uygulama dizininde data klasörü oluştur
        var appDir = AppDomain.CurrentDomain.BaseDirectory;
        _storagePath = Path.Combine(appDir, "data", "jobs.json");
        
        // Klasör yoksa oluştur
        var directory = Path.GetDirectoryName(_storagePath);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }
        
        _jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() }
        };
        
        // Mevcut verileri yükle
        LoadFromFile();
    }

    public Task<MigrationJob?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        _jobs.TryGetValue(id, out var job);
        return Task.FromResult(job);
    }

    public Task<List<MigrationJob>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_jobs.Values.ToList());
    }

    public Task<MigrationJob> CreateAsync(MigrationJob job, CancellationToken cancellationToken = default)
    {
        _jobs[job.Id] = job;
        SaveToFile();
        return Task.FromResult(job);
    }

    public Task UpdateAsync(MigrationJob job, CancellationToken cancellationToken = default)
    {
        _jobs[job.Id] = job;
        SaveToFile();
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        _jobs.TryRemove(id, out _);
        SaveToFile();
        return Task.CompletedTask;
    }

    private void LoadFromFile()
    {
        try
        {
            if (File.Exists(_storagePath))
            {
                var json = File.ReadAllText(_storagePath);
                var jobs = JsonSerializer.Deserialize<List<MigrationJob>>(json, _jsonOptions);
                
                if (jobs != null)
                {
                    foreach (var job in jobs)
                    {
                        // InProgress durumundaki job'ları Paused olarak işaretle
                        // (restart sonrası devam edilebilir)
                        if (job.Status == MigrationStatus.InProgress || 
                            job.Status == MigrationStatus.Analyzing)
                        {
                            job.Status = MigrationStatus.Paused;
                            job.LastError = "Uygulama yeniden başlatıldı. Aktarım duraklatıldı.";
                        }
                        
                        _jobs[job.Id] = job;
                    }
                    
                    Console.WriteLine($"📂 {jobs.Count} migration job yüklendi: {_storagePath}");
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"⚠️ Job store yüklenirken hata: {ex.Message}");
        }
    }

    private void SaveToFile()
    {
        try
        {
            lock (_fileLock)
            {
                var jobs = _jobs.Values.ToList();
                var json = JsonSerializer.Serialize(jobs, _jsonOptions);
                
                // Atomic write: önce temp dosyaya yaz, sonra rename
                var tempPath = _storagePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _storagePath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"⚠️ Job store kaydedilirken hata: {ex.Message}");
        }
    }
}

