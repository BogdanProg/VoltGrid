using VoltGrid.Application.Authorization;
using VoltGrid.Domain;

namespace VoltGrid.Application.Sessions;

public class StartTransactionService
{
    private readonly IConnectorRepository _connectors;
    private readonly ITariffRepository _tariffs;
    private readonly AuthorizationService _authorization;
    private readonly IChargingSessionRepository _sessions;

    public StartTransactionService(
        IConnectorRepository connectors,
        ITariffRepository tariffs,
        AuthorizationService authorization,
        IChargingSessionRepository sessions)
    {
        _connectors = connectors;
        _tariffs = tariffs;
        _authorization = authorization;
        _sessions = sessions;
    }
    
    public async Task<StartTransactionOutcome> StartAsync(StartTransactionCommand command, CancellationToken ct)
    {
        // A repeated start gets the first answer again, even if the tag or the tariff has changed since
        var existing = await _sessions.FindByTransactionAsync(command.StationId, command.TransactionId, ct);
        if (existing is not null)
            return ToRepeatOutcome(existing, command);
        // What no tag can fix comes first, then the driver's tag
        var connector = await _connectors.FindAsync(command.StationId, command.ConnectorNumber, ct);
        if (connector is null)
            return StartTransactionOutcome.UnknownConnector;
        
        var tariff = await _tariffs.FindAsync(connector.TariffId, ct)
            ?? throw new InvalidOperationException($"Tariff {connector.TariffId} not found");
        if (!tariff.IsActive)
            return StartTransactionOutcome.TariffInactive;

        var authorization = await _authorization.AuthorizeAsync(command.IdTag, ct);
        if (authorization.Decision != AuthorizationDecision.Accepted)
            return ToRefusal(authorization.Decision);

        if (await _sessions.HasActiveSessionForTagAsync(authorization.TagId, ct))
            return StartTransactionOutcome.ConcurrentTx;

        var session = ChargingSession.Start(
            stationId: command.StationId,
            connectorNumber: command.ConnectorNumber,
            transactionId: command.TransactionId,
            rfidTagId: authorization.TagId,
            tariffId: tariff.Id,
            pricePerKwh: tariff.PricePerKwh,
            meterStartWh: command.MeterStartWh,
            at: command.StartTime);

        await _sessions.AddAsync(session, ct);
        return StartTransactionOutcome.Accepted;
    }

    private static StartTransactionOutcome ToRepeatOutcome(ChargingSession existing, StartTransactionCommand command)
    {
        var tagId = AuthorizationService.NormaliseTag(command.IdTag);

        return existing.IsSameStart(command.ConnectorNumber, tagId, command.MeterStartWh, command.StartTime)
            ? StartTransactionOutcome.AlreadyStarted
            : StartTransactionOutcome.ConflictingStart;
    }
    
    private static StartTransactionOutcome ToRefusal(AuthorizationDecision decision) => decision switch
    {
        AuthorizationDecision.Blocked => StartTransactionOutcome.TagBlocked,
        AuthorizationDecision.Expired => StartTransactionOutcome.TagExpired,
        AuthorizationDecision.Invalid => StartTransactionOutcome.TagInvalid,
        _ => throw new InvalidOperationException($"Unexpected authorization decision {decision}")
    };
}