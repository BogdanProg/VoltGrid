namespace VoltGrid.Application.Sessions;

public class SessionVersionConflictException : Exception
{
    public SessionVersionConflictException(Guid sessionId, Exception innerException)
        : base($"Session {sessionId} was changed by another writer.", innerException)
    {
    }
}