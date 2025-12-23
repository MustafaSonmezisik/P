using System.Collections.Concurrent;
using PostOra.Core.Entities;
using PostOra.Core.Interfaces;

namespace PostOra.Infrastructure.Services;

/// <summary>
/// In-memory job store (development/test için)
/// Production için Redis veya veritabanı kullanılmalı
/// </summary>
public class InMemoryMigrationJobStore : IMigrationJobStore
{
    private readonly ConcurrentDictionary<Guid, MigrationJob> _jobs = new();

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
        return Task.FromResult(job);
    }

    public Task UpdateAsync(MigrationJob job, CancellationToken cancellationToken = default)
    {
        _jobs[job.Id] = job;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        _jobs.TryRemove(id, out _);
        return Task.CompletedTask;
    }
}

