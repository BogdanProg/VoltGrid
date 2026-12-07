using VoltGrid.Domain;

namespace VoltGrid.Application.Sessions;

public interface IConnectorRepository
{
    Task<Connector?> FindAsync(string stationId, int connectorNumber, CancellationToken ct);
}