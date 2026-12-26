using VoltGrid.Contracts.Station.V1;
using VoltGrid.Application.Sessions;

namespace VoltGrid.Gateway.Handlers;

public class MeterValuesHandler
{
    private readonly ILogger<MeterValuesHandler> _logger;
    private readonly StationAdmission _admission;
    private readonly RecordMeterService _meters;

    public MeterValuesHandler(
        ILogger<MeterValuesHandler> logger,
        StationAdmission admission,
        RecordMeterService meters)
    {
        _logger = logger;
        _admission = admission;
        _meters = meters;
    }

    public async Task<ServerMessage> HandleAsync(StreamState state, MeterValues meterValues, CancellationToken ct)
    {
        if (!await _admission.IsAdmittedAsync(state, ct))
            return ErrorReply(ErrorCode.NotAccepted);

        var invalidField = FindInvalidField(meterValues);
        if (invalidField is not null)
        {
            _logger.LogWarning("MeterValues {TransactionId} from {StationId} refused: invalid {Field}",
                meterValues.TransactionId, state.StationId, invalidField);
            return ErrorReply(ErrorCode.InvalidRequest);
        }

        var command = new RecordMeterCommand(
            StationId: state.StationId,
            TransactionId: meterValues.TransactionId,
            MeterWh: meterValues.MeterWh,
            MeasuredAt: meterValues.Timestamp.ToDateTimeOffset());

        bool recorded;
        try
        {
            recorded = await _meters.RecordAsync(command, ct);
        }
        catch (Exception ex) when (DatabaseErrors.IsUnavailable(ex))
        {
            _logger.LogError(ex, "MeterValues {TransactionId} at {StationId} not recorded: database unavailable",
                command.TransactionId, command.StationId);
            return ErrorReply(ErrorCode.RetryLater);
        }
        catch (SessionVersionConflictException ex)
        {
            _logger.LogWarning(ex, "MeterValues {TransactionId} at {StationId} not recorded: session keeps changing",
                command.TransactionId, command.StationId);
            return ErrorReply(ErrorCode.RetryLater);
        }

        if (recorded)
            _logger.LogInformation(
                "Meter {MeterWh} Wh at {MeasuredAt} recorded for transaction {TransactionId} at {StationId}",
                command.MeterWh, command.MeasuredAt, command.TransactionId, command.StationId);
        else
            _logger.LogWarning(
                "Meter {MeterWh} Wh at {MeasuredAt} for unknown transaction {TransactionId} at {StationId} acknowledged",
                command.MeterWh, command.MeasuredAt, command.TransactionId, command.StationId);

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