using VoltGrid.Application.Telemetry;
namespace VoltGrid.Application.Sessions;

public class RecordMeterService
{
    private const int MaxAttempts = 3;
    private readonly IChargingSessionRepository _sessions;
    private readonly IMeterReadingPublisher _publisher;

    public RecordMeterService(IChargingSessionRepository sessions, IMeterReadingPublisher publisher)
    {
        _sessions = sessions;
        _publisher = publisher;
    }

    // Returns false when the session is unknown
    public async Task<bool> RecordAsync(RecordMeterCommand command, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await TryRecordAsync(command, ct);
            }
            catch (SessionVersionConflictException) when (attempt < MaxAttempts)
            {
                // Another writer was first: read the session again
            }
        }
    }

    private async Task<bool> TryRecordAsync(RecordMeterCommand command, CancellationToken ct)
    {
        var session = await _sessions.FindByTransactionAsync(command.StationId, command.TransactionId, ct);
        if (session is null)
            return false;

        session.RecordMeter(command.MeterWh, command.MeasuredAt);
        await _sessions.UpdateAsync(session, ct);
        
        _publisher.Publish(new MeterReading(
            command.StationId, command.TransactionId, command.MeterWh, command.MeasuredAt));
        return true;
    }
}