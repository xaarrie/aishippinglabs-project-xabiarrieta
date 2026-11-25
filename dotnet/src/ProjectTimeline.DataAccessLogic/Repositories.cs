using Microsoft.EntityFrameworkCore;

namespace ProjectTimeline.DataAccessLogic;

/// <summary>Queries and stages changes for a single audited entity type.</summary>
/// <typeparam name="T">The entity type used by the repository.</typeparam>
public interface IRepository<T> where T : AuditedEntity
{
    /// <summary>Returns a query that callers can compose before execution.</summary>
    IQueryable<T> Query();

    /// <summary>Finds the entity with the given identifier, or returns null.</summary>
    Task<T?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Stages an entity for insertion without saving it.</summary>
    Task AddAsync(T entity, CancellationToken ct = default);

    /// <summary>Stages removal of an entity without saving it.</summary>
    void Remove(T entity);
}

/// <summary>Implements the repository contract with an Entity Framework Core entity set.</summary>
/// <typeparam name="T">The entity type used by the repository.</typeparam>
/// <param name="db">The context that tracks entities and saves changes.</param>
public sealed class Repository<T>(ProjectTimelineDbContext db) : IRepository<T> where T : AuditedEntity
{
    /// <inheritdoc />
    public IQueryable<T> Query() => db.Set<T>();

    /// <inheritdoc />
    public Task<T?> GetAsync(Guid id, CancellationToken ct = default) =>
        db.Set<T>().SingleOrDefaultAsync(x => x.Id == id, ct);

    /// <inheritdoc />
    public Task AddAsync(T entity, CancellationToken ct = default) =>
        // Return the EF tracking operation as a Task; the caller still owns SaveChanges.
        db.Set<T>().AddAsync(entity, ct).AsTask();

    /// <inheritdoc />
    public void Remove(T entity) => db.Set<T>().Remove(entity);
}
