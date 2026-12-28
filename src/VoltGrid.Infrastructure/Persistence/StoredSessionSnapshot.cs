namespace VoltGrid.Infrastructure.Persistence;

public class StoredSessionSnapshot
{
    public Guid SessionId { get; init; }
    public int Version { get; init; }
    public required string State { get; init; }
    public DateTimeOffset TakenAt { get; init; }
}