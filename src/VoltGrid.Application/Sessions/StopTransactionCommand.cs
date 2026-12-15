namespace VoltGrid.Application.Sessions;

public record StopTransactionCommand(
    string StationId,
    string TransactionId,
    decimal MeterStopWh,
    DateTimeOffset StopTime);