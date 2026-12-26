using VoltGrid.Domain;

namespace VoltGrid.Application.Sessions;

public class StopTransactionService
{
    private const int MaxAttempts = 3;
    
    private readonly IChargingSessionRepository _sessions;

    public StopTransactionService(IChargingSessionRepository sessions)
    {
        _sessions = sessions;
    }

    public async Task<StopTransactionResult> StopAsync(StopTransactionCommand command, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await TryStopAsync(command, ct);
            }
            catch (SessionVersionConflictException) when (attempt < MaxAttempts)
            {
                // Another writer was first: read the session again and decide from scratch
            }
        }
    }
    
    private async Task<StopTransactionResult> TryStopAsync(StopTransactionCommand command, CancellationToken ct)
    {
        var session = await _sessions.FindByTransactionAsync(command.StationId, command.TransactionId, ct);
        if (session is null)
            return new StopTransactionResult(StopTransactionOutcome.UnknownTransaction, null, null);

        var outcome = session.Finish(command.MeterStopWh, command.StopTime);
        if (session.NewEvents.Count > 0)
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