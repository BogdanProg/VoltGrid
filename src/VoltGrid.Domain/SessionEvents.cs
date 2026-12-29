namespace VoltGrid.Domain;

public abstract record SessionEvent;

public sealed record SessionStarted(
    Guid SessionId,
    string StationId,
    int ConnectorNumber,
    string TransactionId,
    string RfidTagId,
    Guid TariffId,
    decimal PricePerKwh,
    string Currency,
    int MaxPowerWatts,
    decimal MeterStartWh,
    DateTimeOffset StartedAt) : SessionEvent;

public sealed record MeterRecorded(decimal MeterWh, DateTimeOffset MeasuredAt) : SessionEvent;

public sealed record SessionStopped(decimal MeterStopWh, DateTimeOffset StoppedAt) : SessionEvent;

// The first stop stays valid, this one is kept only for disputes
public sealed record ConflictingStopReceived(decimal MeterStopWh, DateTimeOffset StoppedAt) : SessionEvent;

// Decided once at the stop: replay takes the amount from here and does not count it again
public sealed record CostCalculated(decimal UsedWh, decimal Cost) : SessionEvent;