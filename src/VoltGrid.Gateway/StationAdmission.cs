using Microsoft.EntityFrameworkCore;
using VoltGrid.Domain;
using VoltGrid.Infrastructure.Persistence;

namespace VoltGrid.Gateway;

public class StationAdmission
{
    private readonly ILogger<StationAdmission> _logger;
    private readonly IDbContextFactory<VoltGridDbContext> _dbFactory;

    public StationAdmission(
        ILogger<StationAdmission> logger,
        IDbContextFactory<VoltGridDbContext> dbFactory)
    {
        _logger = logger;
        _dbFactory = dbFactory;
    }

    public async Task<bool> IsAdmittedAsync(StreamState state, CancellationToken ct)
    {
        if (state.AcceptedInStream)
            return true;

        if (state.RefusedInStream)
            return false;

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            return await db.ChargingStations.AnyAsync(
                s => s.Id == state.StationId && s.LastBootStatus == LastBootStatus.Accepted, ct);
        }
        catch (Exception ex) when (DatabaseErrors.IsUnavailable(ex))
        {
            _logger.LogError(ex, "Admission of {StationId} unknown: database unavailable", state.StationId);
            return false;
        }
    }
}