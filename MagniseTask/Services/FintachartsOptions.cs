namespace MagniseTask.Services;

public sealed class FintachartsOptions
{
    public string BaseUrl { get; init; } = "";
    public string Realm { get; init; } = "fintatech";
    public string ClientId { get; init; } = "app-cli";
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    public string WebSocketUrl { get; init; } = "";

    // "auto" tries a few known subscription shapes.
    // You can set it explicitly once the exact schema is known (e.g. "l1" / "bars" / etc).
    public string WebSocketSubscribeMode { get; init; } = "auto";
}

