namespace VoltGrid.Infrastructure.Persistence;

public class StoredSessionEvent
{
    public Guid SessionId { get; init; }
    public int Version { get; init; }
    public required string EventType { get; init; }
    public required string Payload { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
}