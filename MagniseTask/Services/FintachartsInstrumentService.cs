using System.Text.Json;
using MagniseTask.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MagniseTask.Services;

public interface IFintachartsInstrumentService
{
    Task<string?> ResolveInstrumentIdAsync(string symbol, string provider, string kind, CancellationToken ct);
}

public sealed class FintachartsInstrumentService(
    IHttpClientFactory httpClientFactory,
    IFintachartsAuthTokenService tokenService,
    IOptionsMonitor<FintachartsOptions> options,
    IServiceScopeFactory scopeFactory) : IFintachartsInstrumentService
{
    public async Task<string?> ResolveInstrumentIdAsync(string symbol, string provider, string kind, CancellationToken ct)
    {
        // If we already have it in DB, return it.
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var existing = await db.Assets.SingleOrDefaultAsync(a => a.Symbol == symbol, ct);
            if (!string.IsNullOrWhiteSpace(existing?.InstrumentId))
                return existing!.InstrumentId;
        }

        var opt = options.CurrentValue;
        var baseUrl = opt.BaseUrl.TrimEnd('/');
        var url =
            $"{baseUrl}/api/instruments/v1/instruments?provider={Uri.EscapeDataString(provider)}&kind={Uri.EscapeDataString(kind)}&symbol={Uri.EscapeDataString(symbol)}";

        var token = await tokenService.GetAccessTokenAsync(ct);
        var http = httpClientFactory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var resp = await http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode)
            return null;

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        // Expected: { data: [ { id: "...", symbol: "EUR/USD", ... } ], ... }
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return null;

        string? instrumentId = null;
        foreach (var item in data.EnumerateArray())
        {
            var sym = item.TryGetProperty("symbol", out var s) ? s.GetString() : null;
            if (!string.Equals(sym, symbol, StringComparison.OrdinalIgnoreCase))
                continue;

            instrumentId = item.TryGetProperty("id", out var id) ? id.GetString() : null;
            if (!string.IsNullOrWhiteSpace(instrumentId))
                break;
        }

        if (string.IsNullOrWhiteSpace(instrumentId))
            return null;

        // Persist back to DB for later use.
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var asset = await db.Assets.SingleOrDefaultAsync(a => a.Symbol == symbol, ct);
            if (asset is not null && string.IsNullOrWhiteSpace(asset.InstrumentId))
            {
                asset.InstrumentId = instrumentId;
                await db.SaveChangesAsync(ct);
            }
        }

        return instrumentId;
    }
}

