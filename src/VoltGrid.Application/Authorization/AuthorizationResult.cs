using VoltGrid.Domain;

namespace VoltGrid.Application.Authorization;

// The decision and the tag id it was made for, normalised as stored in RfidTags
public record AuthorizationResult(AuthorizationDecision Decision, string TagId);