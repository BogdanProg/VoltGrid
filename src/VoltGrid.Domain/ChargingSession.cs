namespace VoltGrid.Domain;

public class ChargingSession
{
    // Grid voltage can be 10% above nominal, so a full load may exceed the rated power
    private const decimal PowerTolerance = 1.2m;

    private ChargingSession() {}

    public Guid Id { get; private set; }
    
    public DateTimeOffset StartTime { get; private set; }
    
    public DateTimeOffset? EndTime { get; private set; }
    
    public string StationId { get; private set; } = null!;
    
    public int ConnectorNumber { get; private set; }
    
    public string TransactionId { get; private set; } = null!;
    
    public string RfidTagId { get; private set; } = null!;
    
    public Guid TariffId { get; private set; }
    
    public decimal PricePerKwh { get; private set; }
    
    public string Currency { get; private set; } = null!;
    
    public int MaxPowerWatts { get; private set; }
    
    public decimal MeterStartWh { get; private set; }
    
    public decimal? MeterStopWh { get; private set; }
    
    public decimal UsedWh { get; private set; }
    
    public decimal? Cost { get; private set; }
    
    public decimal LastMeterWh { get; private set; }
    
    public DateTimeOffset LastMeterAt { get; private set; }
    
    public ChargingSessionStatus Status { get; private set; }
    

    public int Version { get; private set; }

    private readonly List<SessionEvent> _newEvents = [];
    public IReadOnlyList<SessionEvent> NewEvents => _newEvents;

    public static ChargingSession Start(string stationId,
        int connectorNumber,
        string transactionId,
        string rfidTagId,
        Guid tariffId,
        decimal pricePerKwh,
        string currency,
        int maxPowerWatts,
        decimal meterStartWh,
        DateTimeOffset at)
    {
        var session = new ChargingSession();

        session.Raise(new SessionStarted(
            Guid.CreateVersion7(), stationId, connectorNumber, transactionId, rfidTagId,
            tariffId, pricePerKwh, currency, maxPowerWatts, meterStartWh, ToStoredPrecision(at)));

        return session;
    }

    public static ChargingSession Replay(IReadOnlyList<SessionEvent> events)
    {
        if (events.FirstOrDefault() is not SessionStarted)
            throw new InvalidOperationException("Session history must begin with SessionStarted.");

        var session = new ChargingSession();

        foreach (var sessionEvent in events)
            session.Apply(sessionEvent);

        return session;
    }

    public SessionSnapshot ToSnapshot() => new(
        Id, Version, StationId, ConnectorNumber, TransactionId, RfidTagId, TariffId,
        PricePerKwh, Currency, MaxPowerWatts, MeterStartWh, StartTime, MeterStopWh, EndTime,
        UsedWh, Cost, LastMeterWh, LastMeterAt, Status);

    public static ChargingSession Replay(SessionSnapshot snapshot, IReadOnlyList<SessionEvent> newerEvents)
    {
        var session = new ChargingSession
        {
            Id = snapshot.SessionId,
            Version = snapshot.Version,
            StationId = snapshot.StationId,
            ConnectorNumber = snapshot.ConnectorNumber,
            TransactionId = snapshot.TransactionId,
            RfidTagId = snapshot.RfidTagId,
            TariffId = snapshot.TariffId,
            PricePerKwh = snapshot.PricePerKwh,
            Currency = snapshot.Currency,
            MaxPowerWatts = snapshot.MaxPowerWatts,
            MeterStartWh = snapshot.MeterStartWh,
            StartTime = snapshot.StartTime,
            MeterStopWh = snapshot.MeterStopWh,
            EndTime = snapshot.EndTime,
            UsedWh = snapshot.UsedWh,
            Cost = snapshot.Cost,
            LastMeterWh = snapshot.LastMeterWh,
            LastMeterAt = snapshot.LastMeterAt,
            Status = snapshot.Status
        };

        foreach (var sessionEvent in newerEvents)
            session.Apply(sessionEvent);

        return session;
    }

    public bool IsSameStart(int connectorNumber, string rfidTagId, decimal meterStartWh, DateTimeOffset at) =>
        ConnectorNumber == connectorNumber
        && RfidTagId == rfidTagId
        && MeterStartWh == meterStartWh
        && StartTime == ToStoredPrecision(at);

    public FinishOutcome Finish(decimal meterStopWh, DateTimeOffset at)
    {
        var endTime = ToStoredPrecision(at);

        if (Status == ChargingSessionStatus.Completed)
        {
            if (MeterStopWh == meterStopWh && EndTime == endTime)
                return FinishOutcome.AlreadyFinished;

            Raise(new ConflictingStopReceived(meterStopWh, endTime));
            return FinishOutcome.ConflictingStop;
        }

        if (Status != ChargingSessionStatus.Active)
            throw new InvalidOperationException($"Cannot finish a charging session in status {Status}.");

        Raise(new SessionStopped(meterStopWh, endTime));
        Raise(new CostCalculated(UsedWh, CalculateCost()));
        return FinishOutcome.Finished;
    }

    // Kept even after the stop: a late reading is still a fact
    public void RecordMeter(decimal meterWh, DateTimeOffset at) =>
        Raise(new MeterRecorded(meterWh, ToStoredPrecision(at)));

    // Postgres keeps microseconds, .NET ticks are 100 ns: without trimming, a stop resent
    // with the same time would not equal the value read back from the database
    private static DateTimeOffset ToStoredPrecision(DateTimeOffset at)
    {
        var utc = at.ToUniversalTime();
        return utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    private void Raise(SessionEvent sessionEvent)
    {
        Apply(sessionEvent);
        _newEvents.Add(sessionEvent);
    }

    // Replay runs this on old events: no checks, no clock, no new ids here
    private void Apply(SessionEvent sessionEvent)
    {
        switch (sessionEvent)
        {
            case SessionStarted started:
                Id = started.SessionId;
                StationId = started.StationId;
                ConnectorNumber = started.ConnectorNumber;
                TransactionId = started.TransactionId;
                RfidTagId = started.RfidTagId;
                TariffId = started.TariffId;
                PricePerKwh = started.PricePerKwh;
                Currency = started.Currency;
                MaxPowerWatts = started.MaxPowerWatts;
                MeterStartWh = started.MeterStartWh;
                StartTime = started.StartedAt;
                Status = ChargingSessionStatus.Active;
                LastMeterWh = started.MeterStartWh;
                LastMeterAt = started.StartedAt;
                break;

            case SessionStopped stopped:
                CountUsage(stopped.MeterStopWh, stopped.StoppedAt);
                MeterStopWh = stopped.MeterStopWh;
                EndTime = stopped.StoppedAt;
                Status = ChargingSessionStatus.Completed;
                break;

            case MeterRecorded recorded:
                // The stop closes the bill, a reading after it stays only in the history
                if (Status == ChargingSessionStatus.Active)
                    CountUsage(recorded.MeterWh, recorded.MeasuredAt);
                break;

            case CostCalculated calculated:
                UsedWh = calculated.UsedWh;
                Cost = calculated.Cost;
                break;
            
            case ConflictingStopReceived:
                break;

            default:
                throw new InvalidOperationException(
                    $"Session event {sessionEvent.GetType().Name} is not handled.");
        }

        Version++;
    }

    private void CountUsage(decimal meterWh, DateTimeOffset at)
    {
        // Late or repeated: a newer reading is already counted
        if (at <= LastMeterAt)
            return;

        // The meter only grows, so a smaller value means it was reset and counts from 0 again
        var deltaWh = meterWh >= LastMeterWh
            ? meterWh - LastMeterWh
            : meterWh;

        // More than the connector can deliver: a glitch, the next reading is compared with the last good one
        if (deltaWh > MaxPossibleWh(at - LastMeterAt))
            return;

        UsedWh += deltaWh;
        LastMeterWh = meterWh;
        LastMeterAt = at;
    }

    private decimal MaxPossibleWh(TimeSpan elapsed) =>
        MaxPowerWatts * PowerTolerance * elapsed.Ticks / TimeSpan.TicksPerHour;

    // Half a grosz goes up: by default Math.Round turns 0.945 into 0.94
    private decimal CalculateCost() =>
        Math.Round(UsedWh * PricePerKwh / 1000m, 2, MidpointRounding.AwayFromZero);
}