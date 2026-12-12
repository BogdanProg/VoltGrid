namespace VoltGrid.Domain;

public enum FinishOutcome
{
    Unknown = 0,
    Finished = 1,
    AlreadyFinished = 2,
    // Completed earlier with other values; the first values are kept
    ConflictingStop = 3
}