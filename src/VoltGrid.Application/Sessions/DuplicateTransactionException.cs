namespace VoltGrid.Application.Sessions;

public class DuplicateTransactionException : Exception
{
    public DuplicateTransactionException(string transactionId, Exception innerException)
        : base($"Transaction {transactionId} already has a session.", innerException)
    {
    }
}