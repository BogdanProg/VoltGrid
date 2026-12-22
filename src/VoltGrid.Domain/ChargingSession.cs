namespace VoltGrid.Domain;

public class ChargingSession
{
    private ChargingSession() {}
    
    public Guid Id { get; private set; }
    public DateTimeOffset StartTime { get; private set; }
    public DateTimeOffset? EndTime { get; private set; }
    public string StationId { get; private set; } = null!;
    public int ConnectorNumber{ get; private set;}
    public string TransactionId { get; private set; } = null!;
    public string RfidTagId { get; private set; } = null!;
    public Guid TariffId { get; private set;}
    public decimal PricePerKwh{ get; private set;}
    public decimal MeterStartWh{ get; private set;}
    public decimal? MeterStopWh { get; private set; }
    public ChargingSessionStatus Status { get; private set; }

    public static ChargingSession Start(string stationId,
        int connectorNumber,
        string transactionId, 
        string rfidTagId, 
        Guid tariffId,
        decimal pricePerKwh,
        decimal meterStartWh,
        DateTimeOffset at) => new()
    {   
        Id = Guid.CreateVersion7(),
        StartTime = ToStoredPrecision(at),
        Status = ChargingSessionStatus.Active,
        StationId = stationId,
        ConnectorNumber = connectorNumber,
        TransactionId = transactionId,
        RfidTagId = rfidTagId,
        TariffId = tariffId,
        PricePerKwh = pricePerKwh,
        MeterStartWh = meterStartWh
    };

    public FinishOutcome Finish(decimal meterStopWh, DateTimeOffset at)
    {
        var endTime = ToStoredPrecision(at);

        if (Status == ChargingSessionStatus.Completed)
        {
            return MeterStopWh == meterStopWh && EndTime == endTime
                ? FinishOutcome.AlreadyFinished
                : FinishOutcome.ConflictingStop;
        }

        if (Status != ChargingSessionStatus.Active)
            throw new InvalidOperationException($"Cannot finish a charging session in status {Status}.");

        MeterStopWh = meterStopWh;
        EndTime = endTime;
        Status = ChargingSessionStatus.Completed;
        return FinishOutcome.Finished;
    }

    // Postgres keeps microseconds, .NET ticks are 100 ns: without trimming, a stop resent
    // with the same time would not equal the value read back from the database
    private static DateTimeOffset ToStoredPrecision(DateTimeOffset at)
    {
        var utc = at.ToUniversalTime();
        return utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}