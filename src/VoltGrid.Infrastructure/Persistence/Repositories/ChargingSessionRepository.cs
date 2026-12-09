using Microsoft.EntityFrameworkCore;
using VoltGrid.Application.Sessions;
using VoltGrid.Domain;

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
        await db.SaveChangesAsync(ct);
    }
}