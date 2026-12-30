namespace VoltGrid.Application.Telemetry;

public record MeterReading(
    string StationId,
    string TransactionId,
    decimal MeterWh,
    DateTimeOffset MeasuredAt);