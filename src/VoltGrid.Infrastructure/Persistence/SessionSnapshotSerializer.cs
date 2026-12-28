using System.Text.Json;
using VoltGrid.Domain;

namespace VoltGrid.Infrastructure.Persistence;

public static class SessionSnapshotSerializer
{
    // A missing field must fail loudly instead of becoming 0
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true
    };

    public static StoredSessionSnapshot ToStored(SessionSnapshot snapshot, DateTimeOffset takenAt) => new()
    {
        SessionId = snapshot.SessionId,
        Version = snapshot.Version,
        State = JsonSerializer.Serialize(snapshot, Options),
        TakenAt = takenAt
    };

    public static SessionSnapshot FromStored(StoredSessionSnapshot stored) =>
        JsonSerializer.Deserialize<SessionSnapshot>(stored.State, Options)
        ?? throw new InvalidOperationException(
            $"Empty snapshot in session {stored.SessionId}, version {stored.Version}.");
}