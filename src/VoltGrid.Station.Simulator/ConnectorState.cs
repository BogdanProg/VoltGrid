using VoltGrid.Contracts.Station.V1;

namespace VoltGrid.Station.Simulator;

// What the station knows about one of its connectors; kept for the whole process, so it survives reconnects
public class ConnectorState
{
    public ConnectorState(int number, long meterWh)
    {
        Number = number;
        MeterWh = meterWh;
    }

    public int Number { get; }
    public ConnectorSentStatus Status { get; set; } = ConnectorSentStatus.Available;
    public long MeterWh { get; set; }
}