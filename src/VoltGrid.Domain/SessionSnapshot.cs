namespace VoltGrid.Domain;

public sealed record SessionSnapshot(
    Guid SessionId,
    int Version,
    string StationId,
    int ConnectorNumber,
    string TransactionId,
    string RfidTagId,
    Guid TariffId,
    decimal PricePerKwh,
    string Currency,
    int MaxPowerWatts,
    decimal MeterStartWh,
    DateTimeOffset StartTime,
    decimal? MeterStopWh,
    DateTimeOffset? EndTime,
    decimal UsedWh,
    decimal? Cost,
    decimal LastMeterWh,
    DateTimeOffset LastMeterAt,
    ChargingSessionStatus Status);