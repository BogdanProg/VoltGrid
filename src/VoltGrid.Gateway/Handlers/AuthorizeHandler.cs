using VoltGrid.Application.Authorization;
using VoltGrid.Contracts.Station.V1;
using VoltGrid.Domain;

namespace VoltGrid.Gateway.Handlers;

public class AuthorizeHandler
{
    private readonly ILogger<AuthorizeHandler> _logger;
    private readonly StationAdmission _admission;
    private readonly AuthorizationService _authorization;

    public AuthorizeHandler(
        ILogger<AuthorizeHandler> logger,
        StationAdmission admission,
        AuthorizationService authorization)
    {
        _logger = logger;
        _admission = admission;
        _authorization = authorization;
    }

    public async Task<ServerMessage> HandleAsync(StreamState state, Authorize authorize, CancellationToken ct)
    {
        if (!await _admission.IsAdmittedAsync(state, ct))
        {
            return ErrorReply(ErrorCode.NotAccepted);
        }

        AuthorizationDecision decision;
        try
        {
            decision = (await _authorization.AuthorizeAsync(authorize.IdTag, ct)).Decision;
        }
        catch (Exception ex) when (DatabaseErrors.IsUnavailable(ex))
        {
            _logger.LogError(ex, "Authorize of tag {IdTag} at {StationId} postponed: database unavailable", authorize.IdTag, state.StationId);
            return ErrorReply(ErrorCode.RetryLater);
        }

        _logger.LogInformation("Tag {IdTag} at {StationId}: {Decision}", authorize.IdTag, state.StationId, decision);

        return new ServerMessage
        {
            AuthorizeResponse = new AuthorizeResponse { Status = ToContract(decision) }
        };
    }

    private static AuthorizationStatus ToContract(AuthorizationDecision decision) => decision switch
    {
        AuthorizationDecision.Accepted => AuthorizationStatus.Accepted,
        AuthorizationDecision.Blocked => AuthorizationStatus.Blocked,
        AuthorizationDecision.Expired => AuthorizationStatus.Expired,
        AuthorizationDecision.Invalid => AuthorizationStatus.Invalid,
        _ => throw new InvalidOperationException($"Unexpected authorization decision {decision}")
    };

    private static ServerMessage ErrorReply(ErrorCode code) =>
        new() { Error = new ErrorResponse { Code = code } };
}