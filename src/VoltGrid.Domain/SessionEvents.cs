using VoltGrid.Domain;

namespace VoltGrid.Domain;

public abstract record SessionEvent;

// Grid voltage can be 10% above nominal, so a full load may exceed the rated power
private const decimal PowerTolerance = 1.2m;

// after PricePerKwh


// in the Start parameters, after decimal pricePerKwh
int maxPowerWatts,

// in Start, this line replaces "tariffId, pricePerKwh, meterStartWh, ..."
tariffId, pricePerKwh, maxPowerWatts, meterStartWh, ToStoredPrecision(at)));

// in Apply, case SessionStarted, after PricePerKwh
MaxPowerWatts = started.MaxPowerWatts;

public sealed record SessionStarted(
    Guid SessionId,
    string StationId,
    int ConnectorNumber,
    string TransactionId,
    string RfidTagId,
    Guid TariffId,
    decimal PricePerKwh,
public int MaxPowerWatts { get; private set; }
    decimal MeterStartWh,
    DateTimeOffset StartedAt) : SessionEvent;

public sealed record MeterRecorded(decimal MeterWh, DateTimeOffset MeasuredAt) : SessionEvent;

public sealed record SessionStopped(decimal MeterStopWh, DateTimeOffset StoppedAt) : SessionEvent;

// The first stop stays valid, this one is kept only for disputes
public sealed record ConflictingStopReceived(decimal MeterStopWh, DateTimeOffset StoppedAt) : SessionEvent;

