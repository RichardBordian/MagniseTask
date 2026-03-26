using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace MagniseTask.Services;

public interface IFintachartsClient
{
    Task<PriceSnapshot?> GetLatestHistoricalPriceAsync(string symbol, CancellationToken ct);
}

public sealed class FintachartsClient(
    IHttpClientFactory httpClientFactory,
    IFintachartsAuthTokenService tokenService,
    IFintachartsInstrumentService instrumentService,
    IOptionsMonitor<FintachartsOptions> options,
    ILogger<FintachartsClient> logger) : IFintachartsClient
{
    public async Task<PriceSnapshot?> GetLatestHistoricalPriceAsync(string symbol, CancellationToken ct)
    {
        var opt = options.CurrentValue;
        if (string.IsNullOrWhiteSpace(opt.BaseUrl))
            return null;

        // Business requirement: historical data via REST API.
        // Using Postman collection "bars/count-back" endpoint with barsCount=1 as "latest historical bar".
        // We resolve symbol -> instrumentId via /api/instruments/v1/instruments first.
        var provider = "oanda";
        var kind = "forex";
        var instrumentId = await instrumentService.ResolveInstrumentIdAsync(symbol, provider, kind, ct);
        if (string.IsNullOrWhiteSpace(instrumentId))
            return null;

        var url =
            $"{opt.BaseUrl.TrimEnd('/')}/api/bars/v1/bars/count-back?instrumentId={Uri.EscapeDataString(instrumentId)}&provider={Uri.EscapeDataString(provider)}&interval=1&periodicity=minute&barsCount=1";

        var http = httpClientFactory.CreateClient();
        var token = await tokenService.GetAccessTokenAsync(ct);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var resp = await http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode)
        {
            logger.LogWarning("Historical price request failed ({StatusCode}) for {Symbol}", (int)resp.StatusCode, symbol);
            return null;
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        if (!TryExtractPrice(doc.RootElement, out var price, out var ts))
            return null;

        return new PriceSnapshot(price, ts);
    }

    private static bool TryExtractPrice(JsonElement root, out decimal price, out DateTimeOffset updatedAt)
    {
        // Bars API usually returns arrays of OHLC bars:
        // { "data": [ { "t": "...", "c": 1.2345, ... } ] } OR similar.
        // We try a few common "close" fields first, then "price".

        price = default;
        updatedAt = default;

        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data))
        {
            if (data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0)
            {
                var first = data[0];
                if (TryExtractFromBar(first, out price, out updatedAt))
                    return true;
            }
        }

        if (TryExtractFromBar(root, out price, out updatedAt))
            return true;

        return false;
    }

    private static bool TryExtractFromBar(JsonElement el, out decimal price, out DateTimeOffset updatedAt)
    {
        price = default;
        updatedAt = default;

        if (el.ValueKind != JsonValueKind.Object)
            return false;

        if (!TryGetDecimal(el, ["c", "close", "price", "last", "value"], out price))
            return false;

        if (TryGetDateTimeOffset(el, ["t", "time", "timestamp", "ts", "updatedAt"], out updatedAt))
            return true;

        updatedAt = DateTimeOffset.UtcNow;
        return true;
    }

    private static bool TryGetDecimal(JsonElement el, string[] keys, out decimal value)
    {
        foreach (var k in keys)
        {
            if (!el.TryGetProperty(k, out var p))
                continue;

            if (p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out value))
                return true;

            if (p.ValueKind == JsonValueKind.String && decimal.TryParse(p.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value))
                return true;
        }

        value = default;
        return false;
    }

    private static bool TryGetDateTimeOffset(JsonElement el, string[] keys, out DateTimeOffset value)
    {
        foreach (var k in keys)
        {
            if (!el.TryGetProperty(k, out var p))
                continue;

            if (p.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(p.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out value))
                return true;

            if (p.ValueKind == JsonValueKind.Number)
            {
                // unix seconds or millis
                if (p.TryGetInt64(out var n))
                {
                    value = n > 9_999_999_999
                        ? DateTimeOffset.FromUnixTimeMilliseconds(n)
                        : DateTimeOffset.FromUnixTimeSeconds(n);
                    return true;
                }
            }
        }

        value = default;
        return false;
    }
}

