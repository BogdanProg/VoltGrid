namespace VoltGrid.Gateway.Handlers;

// Values the database would reject are refused as INVALID_REQUEST, not read as "database down"
public static class MessageLimits
{
    private const int MaxTransactionIdLength = 36; // HasMaxLength(36) in ChargingSessionConfiguration
    private const long MaxMeterWh = 999_999_999_999; // numeric(15,3) holds 12 integer digits

    public static bool IsValidTransactionId(string id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= MaxTransactionIdLength;

    public static bool IsValidMeter(long wh) => wh is >= 0 and <= MaxMeterWh;
}