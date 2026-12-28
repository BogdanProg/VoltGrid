namespace VoltGrid.Application.Sessions;

public enum StartTransactionOutcome
{
    Unknown = 0,
    Accepted = 1,
    TagBlocked = 2,
    TagExpired = 3,
    TagInvalid = 4,
    ConcurrentTx = 5,
    UnknownConnector = 6,
    TariffInactive = 7,
    AlreadyStarted = 8,
    ConflictingStart = 9
}