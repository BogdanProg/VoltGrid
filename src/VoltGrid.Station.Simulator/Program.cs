using Grpc.Net.Client;
using VoltGrid.Contracts.Station.V1;
using VoltGrid.Station.Simulator;

const string GatewayAddress = "http://localhost:5205";

var options = new StationOptions(
    StationId: "ST-001",
    Model: "Plus",
    SerialNumber: "123",
    FirmwareVersion: "1.0.5",
    ConnectorNumbers: [1, 2],
    DriverIdTag: args.Length > 0 ? args[0] : "01A1B2C3D4",
    DriverDelaySeconds: 30,
    DriverConnectorNumber: 1,
    ChargingPowerWatts: 11_000,
    ChargingSeconds: 60,
    MeterValuesIntervalSeconds: 10);

using var channel = GrpcChannel.ForAddress(GatewayAddress);
var client = new StationLink.StationLinkClient(channel);

var station = new SimulatedStation(options, client);
await station.RunAsync();