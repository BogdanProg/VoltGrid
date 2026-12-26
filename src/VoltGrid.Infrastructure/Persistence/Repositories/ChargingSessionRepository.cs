using Microsoft.EntityFrameworkCore;
using VoltGrid.Application.Sessions;
using VoltGrid.Domain;
using Npgsql;

namespace VoltGrid.Infrastructure.Persistence.Repositories;

public class ChargingSessionRepository : IChargingSessionRepository
{
    private readonly IDbContextFactory<VoltGridDbContext> _dbFactory;

    public ChargingSessionRepository(IDbContextFactory<VoltGridDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    public async Task<bool> HasActiveSessionForTagAsync(string rfidTagId, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.ChargingSessions.AnyAsync(
            s => s.RfidTagId == rfidTagId && s.Status == ChargingSessionStatus.Active, ct);
    }

    public async Task AddAsync(ChargingSession session, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        db.ChargingSessions.Add(session);
        await SaveWithEventsAsync(db, session, ct);
    }
    public async Task<ChargingSession?> FindByTransactionAsync(string stationId, string transactionId, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.ChargingSessions.SingleOrDefaultAsync(
            s => s.StationId == stationId && s.TransactionId == transactionId, ct);
    }

    public async Task UpdateAsync(ChargingSession session, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        // The session comes from another, already disposed context: mark every column as modified
        db.ChargingSessions.Update(session);
        await SaveWithEventsAsync(db, session, ct);
    }
    
    private static async Task SaveWithEventsAsync(VoltGridDbContext db, ChargingSession session, CancellationToken ct)
    {
        var recordedAt = DateTimeOffset.UtcNow;
        var version = session.Version - session.NewEvents.Count;

        foreach (var sessionEvent in session.NewEvents)
        {
            version++;
            db.SessionEvents.Add(SessionEventSerializer.ToStored(session.Id, version, sessionEvent, recordedAt));
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsVersionTaken(ex))
        {
            throw new SessionVersionConflictException(session.Id, ex);
        }
    }
    
    private static bool IsVersionTaken(DbUpdateException ex) =>
        ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "PK_SessionEvents"
        };
}