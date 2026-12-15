using VoltGrid.Domain;

namespace VoltGrid.Application.Sessions;

public class StopTransactionService
{
    private readonly IChargingSessionRepository _sessions;

    public StopTransactionService(IChargingSessionRepository sessions)
    {
        _sessions = sessions;
    }

    public async Task<StopTransactionResult> StopAsync(StopTransactionCommand command, CancellationToken ct)
    {
        var session = await _sessions.FindByTransactionAsync(command.StationId, command.TransactionId, ct);
        if (session is null)
            return new StopTransactionResult(StopTransactionOutcome.UnknownTransaction, null, null);

        var outcome = session.Finish(command.MeterStopWh, command.StopTime);
        if (outcome == FinishOutcome.Finished)
            await _sessions.UpdateAsync(session, ct);

        return new StopTransactionResult(ToStopOutcome(outcome), session.MeterStopWh, session.EndTime);
    }

    private static StopTransactionOutcome ToStopOutcome(FinishOutcome outcome) => outcome switch
    {
        FinishOutcome.Finished => StopTransactionOutcome.Finished,
        FinishOutcome.AlreadyFinished => StopTransactionOutcome.AlreadyFinished,
        FinishOutcome.ConflictingStop => StopTransactionOutcome.ConflictingStop,
        _ => throw new InvalidOperationException($"Unexpected finish outcome {outcome}")
    };
}