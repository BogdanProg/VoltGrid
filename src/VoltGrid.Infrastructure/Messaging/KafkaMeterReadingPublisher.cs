using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using VoltGrid.Application.Telemetry;

namespace VoltGrid.Infrastructure.Messaging;

public sealed class KafkaMeterReadingPublisher : IMeterReadingPublisher, IDisposable
{
    private const string Topic = "meter-values";

    private readonly ILogger<KafkaMeterReadingPublisher> _logger;
    private readonly IProducer<string, string> _producer;

    public KafkaMeterReadingPublisher(ILogger<KafkaMeterReadingPublisher> logger, ProducerConfig config)
    {
        _logger = logger;
        _producer = new ProducerBuilder<string, string>(config).Build();
    }

    public void Publish(MeterReading reading)
    {
        var message = new Message<string, string>
        {
            Key = reading.StationId,
            Value = JsonSerializer.Serialize(reading)
        };

        try
        {
            _producer.Produce(Topic, message, report =>
            {
                if (report.Error.IsError)
                    LogLost(reading, report.Error);
            });
        }
        catch (ProduceException<string, string> ex)
        {
            // Thrown at once when the local buffer is full
            LogLost(reading, ex.Error);
        }
    }

    public void Dispose()
    {
        // Send what is still in the buffer before the process exits
        _producer.Flush(TimeSpan.FromSeconds(10));
        _producer.Dispose();
    }

    private void LogLost(MeterReading reading, Error error) =>
        _logger.LogError("Meter {MeterWh} Wh at {MeasuredAt} from {StationId} did not reach Kafka: {Reason}",
            reading.MeterWh, reading.MeasuredAt, reading.StationId, error.Reason);
}