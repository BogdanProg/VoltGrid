using Confluent.Kafka;

var config = new ConsumerConfig
{
    BootstrapServers = "localhost:9093",
    GroupId = "test-consumer",
    AutoOffsetReset = AutoOffsetReset.Earliest,
    EnableAutoCommit = false
};
using var consumer = new ConsumerBuilder<string, string>(config).Build();
consumer.Subscribe("meter-values");

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // Let the loop end by itself so that Close is called
    e.Cancel = true;
    stop.Cancel();
};
try
{
    while (true)
    {
        var result = consumer.Consume(stop.Token);
        Console.WriteLine($"partition {result.Partition.Value}, offset {result.Offset.Value}, " +
                          $"{result.Message.Key}: {result.Message.Value}");
    }
}
catch (OperationCanceledException)
{
    Console.WriteLine("Stopped");
}
finally
{
    consumer.Close();
}