namespace FreeTimePlanner.Client.Services;

public sealed class BrowserAuthSession
{
    public string AccessToken { get; init; } = "";
    public string RefreshToken { get; init; } = "";
    public string Email { get; init; } = "";
    public string ClientSessionId { get; init; } = "";
    public long RefreshAtUnixMs { get; init; }
}
public sealed class BrowserSessionRestore
{
    public BrowserAuthSession? Auth { get; init; }
    public bool Expired { get; init; }
}
