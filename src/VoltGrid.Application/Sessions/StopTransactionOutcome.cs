namespace VoltGrid.Application.Sessions;

public enum StopTransactionOutcome
{
    Unknown = 0,
    Finished = 1,
    AlreadyFinished = 2,
    ConflictingStop = 3,
    UnknownTransaction = 4
}