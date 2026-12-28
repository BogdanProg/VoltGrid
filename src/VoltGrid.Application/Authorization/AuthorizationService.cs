using VoltGrid.Domain;

namespace VoltGrid.Application.Authorization;

public class AuthorizationService
{
    private const int MaxTagLength = 20; // OCPP idTag limit, same as HasMaxLength(20) in RfidTagConfiguration

    private readonly IRfidTagRepository _tags;

    public AuthorizationService(IRfidTagRepository tags)
    {
        _tags = tags;
    }

    public async Task<AuthorizationResult> AuthorizeAsync(string idTag, CancellationToken ct)
    {
        var tagId = NormaliseTag(idTag);
        if (tagId.Length == 0 || tagId.Length > MaxTagLength)
            return new AuthorizationResult(AuthorizationDecision.Invalid, tagId);

        var tag = await _tags.FindAsync(tagId, ct);
        if (tag is null)
            return new AuthorizationResult(AuthorizationDecision.Invalid, tagId);

        return new AuthorizationResult(tag.CheckAuthorization(DateTimeOffset.UtcNow), tagId);
    }
    
    public static string NormaliseTag(string idTag) => idTag.Trim().ToUpperInvariant();
}