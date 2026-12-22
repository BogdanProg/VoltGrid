using VoltGrid.Contracts.Station.V1;

namespace VoltGrid.Station.Simulator;

// What the station knows about one of its connectors; kept for the whole process, so it survives reconnects
public class ConnectorState
{
    private long _meterAtSupplyStartWh;

    public ConnectorState(int number, long meterWh)
    {
        Number = number;
        MeterWh = meterWh;
    }

    public int Number { get; }
    public ConnectorSentStatus Status { get; set; } = ConnectorSentStatus.Available;
    public long MeterWh { get; private set; }
    // From an accepted start until the stop is acknowledged
    public string? TransactionId { get; private set; }
    // Null when no energy flows, also while a stop waits for its answer
    public DateTimeOffset? SupplyingSince { get; private set; }
    // One stop = one payload, resent unchanged until it gets an answer
    public StopTransaction? PendingStop { get; set; }

    public void StartCharging(string transactionId, DateTimeOffset at)
    {
        TransactionId = transactionId;
        SupplyingSince = at;
        _meterAtSupplyStartWh = MeterWh;
        Status = ConnectorSentStatus.Charging;
    }

    // The car keeps charging while the link is down, so the meter follows the clock, not the messages
    public long ReadMeter(int powerWatts, DateTimeOffset now)
    {
        if (SupplyingSince is { } since)
            MeterWh = _meterAtSupplyStartWh + (long)((now - since).TotalSeconds * powerWatts / 3600);
        return MeterWh;
    }

    public void StopSupplying(int powerWatts, DateTimeOffset at)
    {
        ReadMeter(powerWatts, at);
        SupplyingSince = null;
    }

    public void FinishCharging()
    {
        TransactionId = null;
        PendingStop = null;
        Status = ConnectorSentStatus.Available;
    }
}