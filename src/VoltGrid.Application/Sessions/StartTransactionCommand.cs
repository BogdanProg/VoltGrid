namespace VoltGrid.Application.Sessions;

public record StartTransactionCommand(
    string StationId,
    int ConnectorNumber,
    string TransactionId,
    string IdTag,
    decimal MeterStartWh,
    DateTimeOffset StartTime);