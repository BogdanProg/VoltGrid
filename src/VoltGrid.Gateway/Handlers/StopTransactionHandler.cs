using VoltGrid.Application.Sessions;
using VoltGrid.Contracts.Station.V1;

namespace VoltGrid.Gateway.Handlers;

public class StopTransactionHandler
{
    private readonly ILogger<StopTransactionHandler> _logger;
    private readonly StationAdmission _admission;
    private readonly StopTransactionService _sessions;

    public StopTransactionHandler(
        ILogger<StopTransactionHandler> logger,
        StationAdmission admission,
        StopTransactionService sessions)
    {
        _logger = logger;
        _admission = admission;
        _sessions = sessions;
    }

    public async Task<ServerMessage> HandleAsync(StreamState state, StopTransaction stop, CancellationToken ct)
    {
        if (!await _admission.IsAdmittedAsync(state, ct))
            return ErrorReply(ErrorCode.NotAccepted);

        var invalidField = FindInvalidField(stop);
        if (invalidField is not null)
        {
            _logger.LogWarning("StopTransaction {TransactionId} from {StationId} refused: invalid {Field}", stop.TransactionId, state.StationId, invalidField);
            return ErrorReply(ErrorCode.InvalidRequest);
        }

        var command = new StopTransactionCommand(
            StationId: state.StationId,
            TransactionId: stop.TransactionId,
            MeterStopWh: stop.MeterStopWh,
            StopTime: stop.StopTime.ToDateTimeOffset());

        StopTransactionResult result;
        try
        {
            result = await _sessions.StopAsync(command, ct);
        }
        
        catch (Exception ex) when (DatabaseErrors.IsUnavailable(ex))
        {
            _logger.LogError(ex, "StopTransaction {TransactionId} at {StationId} postponed: database unavailable", stop.TransactionId, state.StationId);
            return ErrorReply(ErrorCode.RetryLater);
        }
        
        catch (SessionVersionConflictException ex)
        {
            _logger.LogWarning(ex, "StopTransaction {TransactionId} at {StationId} postponed: session keeps changing", stop.TransactionId, state.StationId);
            return ErrorReply(ErrorCode.RetryLater);
        }

        LogOutcome(command, result);
        return new ServerMessage { StopTransactionResponse = new StopTransactionResponse() };
    }

    private void LogOutcome(StopTransactionCommand command, StopTransactionResult result)
    {
        switch (result.Outcome)
        {
            case StopTransactionOutcome.Finished:
            case StopTransactionOutcome.AlreadyFinished:
                _logger.LogInformation("StopTransaction {TransactionId} at {StationId}: {Outcome}, meter {MeterStopWh} Wh",
                    command.TransactionId, command.StationId, result.Outcome, command.MeterStopWh);
                break;
            case StopTransactionOutcome.ConflictingStop:
                _logger.LogWarning("StopTransaction {TransactionId} at {StationId} conflicts with the recorded stop: database {StoredMeterStopWh} Wh at {StoredEndTime}, message {MeterStopWh} Wh at {StopTime}",
                    command.TransactionId, command.StationId, result.StoredMeterStopWh, result.StoredEndTime, command.MeterStopWh, command.StopTime);
                break;
            case StopTransactionOutcome.UnknownTransaction:
                _logger.LogWarning("StopTransaction {TransactionId} at {StationId} for an unknown session acknowledged: meter {MeterStopWh} Wh at {StopTime}",
                    command.TransactionId, command.StationId, command.MeterStopWh, command.StopTime);
                break;
            default:
                throw new InvalidOperationException($"Unexpected stop outcome {result.Outcome}");
        }
    }

    private static string? FindInvalidField(StopTransaction stop)
    {
        if (!MessageLimits.IsValidTransactionId(stop.TransactionId))
            return "transaction_id";
        if (!stop.HasMeterStopWh || !MessageLimits.IsValidMeter(stop.MeterStopWh))
            return "meter_stop_wh";
        if (stop.StopTime is null)
            return "stop_time";
        return null;
    }

    private static ServerMessage ErrorReply(ErrorCode code) =>
        new() { Error = new ErrorResponse { Code = code } };
}