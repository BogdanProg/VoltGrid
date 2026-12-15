namespace VoltGrid.Application.Sessions;

// Stored values are what the database holds after the call, so Gateway can log both sides of a conflict
public record StopTransactionResult(
    StopTransactionOutcome Outcome,
    decimal? StoredMeterStopWh,
    DateTimeOffset? StoredEndTime);