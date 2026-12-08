using Microsoft.EntityFrameworkCore;

namespace Saas.Agenda.Infrastructure.Persistence.Repositories;

internal static class TenantDateAdvisoryLock
{
    public static async Task AcquireAsync(
        AgendaDbContext dbContext,
        Guid tenantId,
        DateOnly dateGmt6,
        CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsNpgsql())
        {
            return;
        }

        var bytes = tenantId.ToByteArray();
        var key1 = BitConverter.ToInt32(bytes, 0) ^ BitConverter.ToInt32(bytes, 4);
        var key2 = dateGmt6.DayNumber;

        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({key1}, {key2})",
            cancellationToken);
    }

    public static async Task<T> ExecuteWithLockAsync<T>(
        AgendaDbContext dbContext,
        Guid tenantId,
        DateOnly dateGmt6,
        Func<Task<(T Result, bool Commit)>> action,
        CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsNpgsql())
        {
            var (result, _) = await action();
            return result;
        }

        var strategy = dbContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            await AcquireAsync(dbContext, tenantId, dateGmt6, cancellationToken);
            var (result, commit) = await action();
            if (commit)
            {
                await tx.CommitAsync(cancellationToken);
            }
            else
            {
                await tx.RollbackAsync(cancellationToken);
            }

            return result;
        });
    }
}
