namespace VoltGrid.Application.Sessions;

public record RecordMeterCommand(
    string StationId,
    string TransactionId,
    decimal MeterWh,
    DateTimeOffset MeasuredAt);