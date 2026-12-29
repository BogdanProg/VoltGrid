using System.Text.Json;
using VoltGrid.Domain;

namespace VoltGrid.Infrastructure.Persistence;

public static class SessionEventSerializer
{
    // These names are stored forever: renaming a class must not change them
    private static readonly Dictionary<string, Type> TypesByName = new()
    {
        ["SessionStarted"] = typeof(SessionStarted),
        ["MeterRecorded"] = typeof(MeterRecorded),
        ["SessionStopped"] = typeof(SessionStopped),
        ["ConflictingStopReceived"] = typeof(ConflictingStopReceived),
        ["ConflictingStopReceived"] = typeof(ConflictingStopReceived),
        ["CostCalculated"] = typeof(CostCalculated)
    };

    private static readonly Dictionary<Type, string> NamesByType =
        TypesByName.ToDictionary(pair => pair.Value, pair => pair.Key);

    // A missing field must fail loudly instead of becoming 0
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true
    };
    
    public static StoredSessionEvent ToStored(
        Guid sessionId, int version, SessionEvent sessionEvent, DateTimeOffset recordedAt)
    {
        var type = sessionEvent.GetType();
        if (!NamesByType.TryGetValue(type, out var name))
            throw new InvalidOperationException($"Session event {type.Name} has no stored name.");

        return new StoredSessionEvent
        {
            SessionId = sessionId,
            Version = version,
            EventType = name,
            // The real type is required: as SessionEvent it would be written as {}
            Payload = JsonSerializer.Serialize(sessionEvent, type, Options),
            RecordedAt = recordedAt
        };
    }
    
    public static SessionEvent FromStored(StoredSessionEvent stored)
    {
        if (!TypesByName.TryGetValue(stored.EventType, out var type))
            throw new InvalidOperationException(
                $"Unknown event type {stored.EventType} in session {stored.SessionId}, version {stored.Version}.");

        return (SessionEvent)(JsonSerializer.Deserialize(stored.Payload, type, Options)
                              ?? throw new InvalidOperationException(
                                  $"Empty payload in session {stored.SessionId}, version {stored.Version}."));
    }
}