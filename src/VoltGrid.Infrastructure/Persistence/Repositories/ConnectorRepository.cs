using Microsoft.EntityFrameworkCore;
using VoltGrid.Application.Sessions;
using VoltGrid.Domain;

namespace VoltGrid.Infrastructure.Persistence.Repositories;

public class ConnectorRepository : IConnectorRepository
{
    private readonly IDbContextFactory<VoltGridDbContext> _dbFactory;

    public ConnectorRepository(IDbContextFactory<VoltGridDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    public async Task<Connector?> FindAsync(string stationId, int connectorNumber, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        // Key values in the order of HasKey: (StationId, Number)
        return await db.Connectors.FindAsync([stationId, connectorNumber], ct);
    }
}