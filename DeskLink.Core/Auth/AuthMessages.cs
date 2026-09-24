namespace DeskLink.Core;

public sealed record AuthChallenge(string Pin);
public sealed record AuthResponse(string Pin);
