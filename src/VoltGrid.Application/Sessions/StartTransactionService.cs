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
        if (await FindRepeatAsync(command, ct) is { } repeat)
            return repeat;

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
            return await FindRepeatAsync(command, ct) ?? StartTransactionOutcome.ConcurrentTx;

        var session = ChargingSession.Start(
            stationId: command.StationId,
            connectorNumber: command.ConnectorNumber,
            transactionId: command.TransactionId,
            rfidTagId: authorization.TagId,
            tariffId: tariff.Id,
            pricePerKwh: tariff.PricePerKwh,
            currency: tariff.Currency,
            maxPowerWatts: connector.MaxPowerWatts,
            meterStartWh: command.MeterStartWh,
            at: command.StartTime);

        try
        {
            await _sessions.AddAsync(session, ct);
            return StartTransactionOutcome.Accepted;
        }
        catch (DuplicateTransactionException)
        {
            return await FindRepeatAsync(command, ct)
                   ?? throw new InvalidOperationException($"Transaction {command.TransactionId} is taken but its session is not found");
        }
        catch (TagAlreadyChargingException)
        {
            return await FindRepeatAsync(command, ct) ?? StartTransactionOutcome.ConcurrentTx;
        }
    }

    private async Task<StartTransactionOutcome?> FindRepeatAsync(StartTransactionCommand command, CancellationToken ct)
    {
        var existing = await _sessions.FindByTransactionAsync(command.StationId, command.TransactionId, ct);
        if (existing is null)
            return null;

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