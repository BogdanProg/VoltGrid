using VoltGrid.Domain;

namespace VoltGrid.Application.Sessions;

public interface IChargingSessionRepository
{
    Task<bool> HasActiveSessionForTagAsync(string rfidTagId, CancellationToken ct);

    Task AddAsync(ChargingSession session, CancellationToken ct);
}