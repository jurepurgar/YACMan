namespace YACMan.Rdp;

public sealed record RdpDisconnectInfo(int Reason, int? ExtendedReason = null, string? Description = null, string? DescriptionError = null);
