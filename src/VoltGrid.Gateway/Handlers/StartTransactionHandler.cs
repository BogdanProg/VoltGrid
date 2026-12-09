using VoltGrid.Application.Sessions;
using VoltGrid.Contracts.Station.V1;

namespace VoltGrid.Gateway.Handlers;

public class StartTransactionHandler
{
    private const int MaxTransactionIdLength = 36; // HasMaxLength(36) in ChargingSessionConfiguration
    private const long MaxMeterWh = 999_999_999_999; // numeric(15,3) holds 12 integer digits

    private readonly ILogger<StartTransactionHandler> _logger;
    private readonly StationAdmission _admission;
    private readonly StartTransactionService _sessions;

    public StartTransactionHandler(
        ILogger<StartTransactionHandler> logger,
        StationAdmission admission,
        StartTransactionService sessions)
    {
        _logger = logger;
        _admission = admission;
        _sessions = sessions;
    }

    public async Task<ServerMessage> HandleAsync(StreamState state, StartTransaction start, CancellationToken ct)
    {
        if (!await _admission.IsAdmittedAsync(state, ct))
            return ErrorReply(ErrorCode.NotAccepted);

        var invalidField = FindInvalidField(start);
        if (invalidField is not null)
        {
            _logger.LogWarning("StartTransaction from {StationId} refused: invalid {Field}", state.StationId, invalidField);
            return ErrorReply(ErrorCode.InvalidRequest);
        }

        var command = new StartTransactionCommand(
            StationId: state.StationId,
            ConnectorNumber: start.ConnectorNumber,
            TransactionId: start.TransactionId,
            IdTag: start.IdTag,
            MeterStartWh: start.MeterStartWh,
            StartTime: start.StartTime.ToDateTimeOffset());

        StartTransactionOutcome outcome;
        try
        {
            outcome = await _sessions.StartAsync(command, ct);
        }
        catch (Exception ex) when (DatabaseErrors.IsUnavailable(ex))
        {
            _logger.LogError(ex, "StartTransaction {TransactionId} at {StationId} postponed: database unavailable", start.TransactionId, state.StationId);
            return ErrorReply(ErrorCode.RetryLater);
        }

        if (outcome is StartTransactionOutcome.UnknownConnector or StartTransactionOutcome.TariffInactive)
        {
            _logger.LogWarning("StartTransaction {TransactionId} at {StationId} connector {ConnectorNumber} refused: {Outcome}", start.TransactionId, state.StationId, start.ConnectorNumber, outcome);
            return ErrorReply(ErrorCode.InvalidRequest);
        }

        _logger.LogInformation("StartTransaction {TransactionId} at {StationId} connector {ConnectorNumber}: {Outcome}", start.TransactionId, state.StationId, start.ConnectorNumber, outcome);

        return new ServerMessage
        {
            StartTransactionResponse = new StartTransactionResponse { Status = ToContract(outcome) }
        };
    }

    // Values the database would reject: refused honestly instead of a database error read as "database down"
    private static string? FindInvalidField(StartTransaction start)
    {
        if (string.IsNullOrWhiteSpace(start.TransactionId) || start.TransactionId.Length > MaxTransactionIdLength)
            return "transaction_id";
        if (!start.HasMeterStartWh || start.MeterStartWh is < 0 or > MaxMeterWh)
            return "meter_start_wh";
        if (start.StartTime is null)
            return "start_time";
        return null;
    }

    private static AuthorizationStatus ToContract(StartTransactionOutcome outcome) => outcome switch
    {
        StartTransactionOutcome.Accepted => AuthorizationStatus.Accepted,
        StartTransactionOutcome.TagBlocked => AuthorizationStatus.Blocked,
        StartTransactionOutcome.TagExpired => AuthorizationStatus.Expired,
        StartTransactionOutcome.TagInvalid => AuthorizationStatus.Invalid,
        StartTransactionOutcome.ConcurrentTx => AuthorizationStatus.ConcurrentTx,
        _ => throw new InvalidOperationException($"Unexpected start outcome {outcome}")
    };

    private static ServerMessage ErrorReply(ErrorCode code) =>
        new() { Error = new ErrorResponse { Code = code } };
}