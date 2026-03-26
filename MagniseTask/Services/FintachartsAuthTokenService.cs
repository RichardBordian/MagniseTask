using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace MagniseTask.Services;

public interface IFintachartsAuthTokenService
{
    Task<string> GetAccessTokenAsync(CancellationToken ct);
}

public sealed class FintachartsAuthTokenService(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<FintachartsOptions> options,
    ILogger<FintachartsAuthTokenService> logger) : IFintachartsAuthTokenService
{
    private readonly object _lock = new();
    private string? _token;
    private DateTimeOffset _expiresAt = DateTimeOffset.MinValue;

    public async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(_token) && _expiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
                return _token;
        }

        var opt = options.CurrentValue;
        if (string.IsNullOrWhiteSpace(opt.BaseUrl))
            throw new InvalidOperationException("Fintacharts:BaseUrl is required.");
        if (string.IsNullOrWhiteSpace(opt.Username) || string.IsNullOrWhiteSpace(opt.Password))
            throw new InvalidOperationException("Fintacharts:Username and Fintacharts:Password are required.");

        var url = $"{opt.BaseUrl.TrimEnd('/')}/identity/realms/{Uri.EscapeDataString(opt.Realm)}/protocol/openid-connect/token";
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["client_id"] = opt.ClientId,
            ["username"] = opt.Username,
            ["password"] = opt.Password
        };

        var http = httpClientFactory.CreateClient();
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var resp = await http.PostAsync(url, new FormUrlEncodedContent(form), ct);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            logger.LogWarning("Token request failed ({StatusCode}). Body: {Body}", (int)resp.StatusCode, body);
            throw new InvalidOperationException("Failed to obtain Fintacharts access token.");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        var root = doc.RootElement;
        var token = root.TryGetProperty("access_token", out var at) ? at.GetString() : null;
        var expiresIn = root.TryGetProperty("expires_in", out var ei) && ei.TryGetInt32(out var s) ? s : 300;

        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Token response missing access_token.");

        lock (_lock)
        {
            _token = token;
            _expiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
            return _token;
        }
    }
}

