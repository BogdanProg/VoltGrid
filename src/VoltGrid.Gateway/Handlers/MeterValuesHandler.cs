using VoltGrid.Contracts.Station.V1;

namespace VoltGrid.Gateway.Handlers;

// Readings are only logged until Kafka at 7.2
public class MeterValuesHandler
{
    private readonly ILogger<MeterValuesHandler> _logger;
    private readonly StationAdmission _admission;

    public MeterValuesHandler(ILogger<MeterValuesHandler> logger, StationAdmission admission)
    {
        _logger = logger;
        _admission = admission;
    }

    public async Task<ServerMessage> HandleAsync(StreamState state, MeterValues meterValues, CancellationToken ct)
    {
        if (!await _admission.IsAdmittedAsync(state, ct))
            return ErrorReply(ErrorCode.NotAccepted);

        var invalidField = FindInvalidField(meterValues);
        if (invalidField is not null)
        {
            _logger.LogWarning("MeterValues {TransactionId} from {StationId} refused: invalid {Field}", meterValues.TransactionId, state.StationId, invalidField);
            return ErrorReply(ErrorCode.InvalidRequest);
        }

        _logger.LogInformation("Meter {MeterWh} Wh at {Timestamp} for transaction {TransactionId} at {StationId}",
            meterValues.MeterWh, meterValues.Timestamp.ToDateTimeOffset(), meterValues.TransactionId, state.StationId);

        return new ServerMessage { MeterValuesResponse = new MeterValuesResponse() };
    }

    private static string? FindInvalidField(MeterValues meterValues)
    {
        if (!MessageLimits.IsValidTransactionId(meterValues.TransactionId))
            return "transaction_id";
        if (!meterValues.HasMeterWh || !MessageLimits.IsValidMeter(meterValues.MeterWh))
            return "meter_wh";
        if (meterValues.Timestamp is null)
            return "timestamp";
        return null;
    }

    private static ServerMessage ErrorReply(ErrorCode code) =>
        new() { Error = new ErrorResponse { Code = code } };
}