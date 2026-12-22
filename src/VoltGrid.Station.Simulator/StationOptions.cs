namespace VoltGrid.Station.Simulator;

public record StationOptions(
    string StationId,
    string Model,
    string SerialNumber,
    string FirmwareVersion,
    IReadOnlyList<int> ConnectorNumbers,
    string DriverIdTag,
    int DriverDelaySeconds,
    int DriverConnectorNumber,
    int ChargingPowerWatts,
    int ChargingSeconds,
    int MeterValuesIntervalSeconds);