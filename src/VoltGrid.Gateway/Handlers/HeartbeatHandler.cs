using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using VoltGrid.Contracts.Station.V1;
using VoltGrid.Infrastructure.Persistence;

namespace VoltGrid.Gateway.Handlers;

public class HeartbeatHandler
{
    private readonly ILogger<HeartbeatHandler> _logger;
    private readonly IDbContextFactory<VoltGridDbContext> _dbFactory;
    private readonly StationAdmission _admission;

    public HeartbeatHandler(
        ILogger<HeartbeatHandler> logger,
        IDbContextFactory<VoltGridDbContext> dbFactory,
        StationAdmission admission)
    {
        _logger = logger;
        _dbFactory = dbFactory;
        _admission = admission;
    }

    public async Task<ServerMessage> HandleAsync(StreamState state, CancellationToken ct)
    {
        if (!await _admission.IsAdmittedAsync(state, ct))
        {
            return NotAccepted();
        }

        try
        {
            if (!await RecordHeartbeatAsync(state.StationId, ct))
            {
                return NotAccepted();
            }
        }
        catch (Exception ex) when (DatabaseErrors.IsUnavailable(ex))
        {
            _logger.LogError(ex, "Heartbeat of {StationId} not recorded: database unavailable", state.StationId);
        }

        return new ServerMessage
        {
            HeartbeatResponse = new HeartbeatResponse { CurrentTime = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow) }
        };
    }

    private async Task<bool> RecordHeartbeatAsync(string stationId, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var station = await db.ChargingStations.FindAsync([stationId], ct);
        if (station is null)
        {
            return false;
        }

        station.RecordHeartbeat(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private static ServerMessage NotAccepted() =>
        new() { Error = new ErrorResponse { Code = ErrorCode.NotAccepted } };
}