using Microsoft.EntityFrameworkCore;
using VoltGrid.Application.Sessions;
using VoltGrid.Domain;
using Npgsql;

namespace VoltGrid.Infrastructure.Persistence.Repositories;

public class ChargingSessionRepository : IChargingSessionRepository
{
    private const int SnapshotInterval = 50;
    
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

        try
        {
            await SaveWithEventsAsync(db, session, ct);
        }
        catch (DbUpdateException ex) when (IsTransactionTaken(ex))
        {
            throw new DuplicateTransactionException(session.TransactionId, ex);
        }
        catch (DbUpdateException ex) when (IsTagCharging(ex))
        {
            throw new TagAlreadyChargingException(session.RfidTagId, ex);
        }
    }
    public async Task<ChargingSession?> FindByTransactionAsync(string stationId, string transactionId, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        // The table is used only to find the id, the state comes from the events
        var sessionId = await db.ChargingSessions
            .Where(s => s.StationId == stationId && s.TransactionId == transactionId)
            .Select(s => (Guid?)s.Id)
            .SingleOrDefaultAsync(ct);

        if (sessionId is null)
            return null;

        var snapshot = await db.SessionSnapshots
            .AsNoTracking()
            .Where(s => s.SessionId == sessionId.Value)
            .OrderByDescending(s => s.Version)
            .FirstOrDefaultAsync(ct);

        var snapshotVersion = snapshot?.Version ?? 0;

        var rows = await db.SessionEvents
            .AsNoTracking()
            .Where(e => e.SessionId == sessionId.Value && e.Version > snapshotVersion)
            .OrderBy(e => e.Version)
            .ToListAsync(ct);

        var events = rows.Select(SessionEventSerializer.FromStored).ToList();

        return snapshot is null
            ? ChargingSession.Replay(events)
            : ChargingSession.Replay(SessionSnapshotSerializer.FromStored(snapshot), events);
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
        var savedVersion = session.Version - session.NewEvents.Count;
        var version = savedVersion;

        foreach (var sessionEvent in session.NewEvents)
        {
            version++;
            db.SessionEvents.Add(SessionEventSerializer.ToStored(session.Id, version, sessionEvent, recordedAt));
        }

        // Not version % 50 == 0: a save with several events could jump over 50
        if (session.Version / SnapshotInterval > savedVersion / SnapshotInterval)
            db.SessionSnapshots.Add(SessionSnapshotSerializer.ToStored(session.ToSnapshot(), recordedAt));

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
            ConstraintName: "PK_SessionEvents" or "PK_SessionSnapshots"
        };
    
    private static bool IsTransactionTaken(DbUpdateException ex) =>
        ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_ChargingSessions_StationId_TransactionId"
        };
    private static bool IsTagCharging(DbUpdateException ex) =>
        ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_ChargingSessions_RfidTagId"
        };
}