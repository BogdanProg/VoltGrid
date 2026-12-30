namespace VoltGrid.Application.Telemetry;

public interface IMeterReadingPublisher
{
    void Publish(MeterReading reading);
}