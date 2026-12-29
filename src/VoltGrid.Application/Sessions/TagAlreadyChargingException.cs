namespace VoltGrid.Application.Sessions;

public class TagAlreadyChargingException : Exception
{
    public TagAlreadyChargingException(string rfidTagId, Exception innerException)
        : base($"Tag {rfidTagId} already has an active session.", innerException)
    {
    }
}