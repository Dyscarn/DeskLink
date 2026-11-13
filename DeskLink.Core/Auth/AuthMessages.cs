namespace DeskLink.Core;

public sealed record AuthChallenge(byte[] Challenge, string ServerFingerprint);
public sealed record AuthResponse(byte[] Proof);
