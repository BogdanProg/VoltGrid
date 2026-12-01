using Microsoft.EntityFrameworkCore;
using VoltGrid.Contracts.Station.V1;
using VoltGrid.Domain;
using VoltGrid.Infrastructure.Persistence;

namespace VoltGrid.Gateway.Handlers;

public class StatusNotificationHandler
{
    private readonly ILogger<StatusNotificationHandler> _logger;
    private readonly IDbContextFactory<VoltGridDbContext> _dbFactory;
    private readonly StationAdmission _admission;

    public StatusNotificationHandler(
        ILogger<StatusNotificationHandler> logger,
        IDbContextFactory<VoltGridDbContext> dbFactory,
        StationAdmission admission)
    {
        _logger = logger;
        _dbFactory = dbFactory;
        _admission = admission;
    }

    public async Task<ServerMessage> HandleAsync(StreamState state, StatusNotification notification, CancellationToken ct)
    {
        var connectorStatus = ToDomain(notification.ConnectorStatus);
        if (connectorStatus is ConnectorStatus.Unknown)
        {
            _logger.LogWarning("Station {StationId} connector {ConnectorNumber} reported unrecognised status {ReportedStatus}, recorded as Unknown", state.StationId, notification.ConnectorNumber, notification.ConnectorStatus);
        }

        if (!await _admission.IsAdmittedAsync(state, ct))
        {
            return ErrorReply(ErrorCode.NotAccepted);
        }

        try
        {
            await RecordConnectorStatusAsync(state.StationId, notification.ConnectorNumber, connectorStatus, ct);
        }
        catch (Exception ex) when (DatabaseErrors.IsUnavailable(ex))
        {
            _logger.LogError(ex, "Status of {StationId} connector {ConnectorNumber} not recorded: database unavailable", state.StationId, notification.ConnectorNumber);
            return ErrorReply(ErrorCode.RetryLater);
        }

        return new ServerMessage { StatusNotificationResponse = new StatusNotificationResponse() };
    }

    private async Task RecordConnectorStatusAsync(
        string stationId, int connectorNumber, ConnectorStatus status, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var connector = await db.Connectors.FindAsync([stationId, connectorNumber], ct);
        if (connector is null)
        {
            _logger.LogWarning("For {StationId} Connector {ConnectorNumber} not found, status {Status} can't be changed", stationId, connectorNumber, status);
            return;
        }

        connector.ChangeStatus(status);
        await db.SaveChangesAsync(ct);
    }

    private static ServerMessage ErrorReply(ErrorCode code) =>
        new() { Error = new ErrorResponse { Code = code } };

    private static ConnectorStatus ToDomain(ConnectorSentStatus status) => status switch
    {
        ConnectorSentStatus.Available => ConnectorStatus.Available,
        ConnectorSentStatus.Occupied => ConnectorStatus.Occupied,
        ConnectorSentStatus.Charging => ConnectorStatus.Charging,
        ConnectorSentStatus.Faulted => ConnectorStatus.Faulted,
        ConnectorSentStatus.Unavailable => ConnectorStatus.Unavailable,
        _ => ConnectorStatus.Unknown
    };
}