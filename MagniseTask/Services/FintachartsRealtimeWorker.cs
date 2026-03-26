using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using MagniseTask.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MagniseTask.Services;

public sealed class FintachartsRealtimeWorker(
    IServiceScopeFactory scopeFactory,
    IFintachartsAuthTokenService tokenService,
    IFintachartsInstrumentService instrumentService,
    IOptionsMonitor<FintachartsOptions> options,
    IPriceCache cache,
    ILogger<FintachartsRealtimeWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var opt = options.CurrentValue;
                if (string.IsNullOrWhiteSpace(opt.WebSocketUrl))
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                    continue;
                }

                var token = await tokenService.GetAccessTokenAsync(stoppingToken);
                var wsUrl = BuildWsUrl(opt.WebSocketUrl, token);

                var subs = await BuildSubscriptionsAsync(stoppingToken);
                if (subs.Count == 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                    continue;
                }

                using var ws = new ClientWebSocket();
                logger.LogInformation("Connecting to realtime WS {WsUrl}", opt.WebSocketUrl);
                await ws.ConnectAsync(wsUrl, stoppingToken);

                // Expect a session message first (per your sample).
                _ = await ReceiveOneMessageAsync(ws, stoppingToken);

                foreach (var msg in BuildSubscribeMessages(subs, opt.WebSocketSubscribeMode))
                {
                    await ws.SendAsync(Encoding.UTF8.GetBytes(msg), WebSocketMessageType.Text, true, stoppingToken);
                }

                logger.LogInformation("Realtime WS subscribed to {Count} instruments", subs.Count);
                await ReceiveLoopAsync(ws, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Realtime WS loop failed; reconnecting soon");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private static Uri BuildWsUrl(string baseWsUrl, string token)
    {
        // Provided: wss://platform.fintacharts.com/api/streaming/ws/v1/realtime?token=ACCESS_TOKEN
        var uri = new Uri(baseWsUrl);
        var qb = uri.Query;
        var tokenParam = $"token={Uri.EscapeDataString(token)}";
        var query = string.IsNullOrWhiteSpace(qb) ? tokenParam : qb.TrimStart('?') + "&" + tokenParam;
        var builder = new UriBuilder(uri) { Query = query };
        return builder.Uri;
    }

    private async Task<List<(string Symbol, string Provider, string Kind, string InstrumentId)>> BuildSubscriptionsAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var assets = await db.Assets.AsNoTracking().OrderBy(a => a.Symbol).ToListAsync(ct);

        var subs = new List<(string, string, string, string)>();
        foreach (var a in assets)
        {
            var provider = string.IsNullOrWhiteSpace(a.Provider) ? "oanda" : a.Provider;
            var kind = string.IsNullOrWhiteSpace(a.Kind) ? "forex" : a.Kind;
            var instrumentId = a.InstrumentId;

            if (string.IsNullOrWhiteSpace(instrumentId))
                instrumentId = await instrumentService.ResolveInstrumentIdAsync(a.Symbol, provider, kind, ct);

            if (!string.IsNullOrWhiteSpace(instrumentId))
                subs.Add((a.Symbol, provider, kind, instrumentId!));
        }

        return subs;
    }

    private static IEnumerable<string> BuildSubscribeMessages(
        List<(string Symbol, string Provider, string Kind, string InstrumentId)> subs,
        string mode)
    {
        // We don't yet have the official subscribe schema. To still satisfy the task and be usable,
        // "auto" sends a few common variants; server will ignore unknown ones.
        // Once you provide the exact schema, set WebSocketSubscribeMode and we’ll keep only that.
        mode = string.IsNullOrWhiteSpace(mode) ? "auto" : mode.Trim().ToLowerInvariant();

        if (mode is "auto")
        {
            foreach (var msg in BuildSubscribeMessages(subs, "instrumentIds"))
                yield return msg;
            foreach (var msg in BuildSubscribeMessages(subs, "instruments"))
                yield return msg;
            foreach (var msg in BuildSubscribeMessages(subs, "l1"))
                yield return msg;
            yield break;
        }

        if (mode is "instrumentids")
        {
            var ids = subs.Select(s => s.InstrumentId).Distinct().ToArray();
            yield return JsonSerializer.Serialize(new
            {
                type = "subscribe",
                instrumentIds = ids
            });
            yield break;
        }

        if (mode is "instruments")
        {
            yield return JsonSerializer.Serialize(new
            {
                type = "subscribe",
                instruments = subs.Select(s => new { instrumentId = s.InstrumentId, provider = s.Provider }).ToArray()
            });
            yield break;
        }

        if (mode is "l1")
        {
            foreach (var s in subs)
            {
                yield return JsonSerializer.Serialize(new
                {
                    type = "l1-subscribe",
                    instrumentId = s.InstrumentId,
                    provider = s.Provider
                });
            }
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            var msg = await ReceiveOneMessageAsync(ws, ct);
            if (string.IsNullOrWhiteSpace(msg))
                continue;

            if (!TryParsePriceUpdate(msg, out var instrumentId, out var snapshot))
                continue;

            var symbol = await TryMapInstrumentIdToSymbolAsync(instrumentId, ct);
            if (symbol is null)
                continue;

            cache.Upsert(symbol, snapshot);
            await PersistAsync(symbol, snapshot, ct);
        }
    }

    private static async Task<string?> ReceiveOneMessageAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        var sb = new StringBuilder();
        WebSocketReceiveResult? result;
        do
        {
            result = await ws.ReceiveAsync(buf, ct);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;
            sb.Append(Encoding.UTF8.GetString(buf, 0, result.Count));
        } while (!result.EndOfMessage);

        return sb.ToString();
    }

    private async Task<string?> TryMapInstrumentIdToSymbolAsync(string instrumentId, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Assets.AsNoTracking()
            .Where(a => a.InstrumentId == instrumentId)
            .Select(a => a.Symbol)
            .SingleOrDefaultAsync(ct);
    }

    private async Task PersistAsync(string symbol, PriceSnapshot snapshot, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var asset = await db.Assets.SingleOrDefaultAsync(a => a.Symbol == symbol, ct);
        if (asset is null)
            return;

        db.AssetPrices.Add(new Models.AssetPrice
        {
            AssetId = asset.Id,
            Price = snapshot.Price,
            UpdatedAt = snapshot.UpdatedAt
        });

        await db.SaveChangesAsync(ct);
    }

    private static bool TryParsePriceUpdate(string json, out string instrumentId, out PriceSnapshot snapshot)
    {
        instrumentId = "";
        snapshot = default;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // Ignore session / keepalive messages
            if (root.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
            {
                var t = typeEl.GetString();
                if (string.Equals(t, "session", StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            // Common shapes:
            // { instrumentId: "...", price: 1.23, timestamp: ... }
            // { data: { instrumentId: "...", last: 1.23, t: ... } }
            var payload = root;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                payload = data;

            if (!TryGetString(payload, ["instrumentId", "iid", "id"], out instrumentId))
                return false;

            if (!TryGetDecimal(payload, ["price", "p", "last", "c", "close", "value"], out var price))
                return false;

            if (!TryGetDateTimeOffset(payload, ["updatedAt", "timestamp", "time", "t", "ts"], out var ts))
                ts = DateTimeOffset.UtcNow;

            snapshot = new PriceSnapshot(price, ts);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetString(JsonElement el, string[] keys, out string value)
    {
        foreach (var k in keys)
        {
            if (!el.TryGetProperty(k, out var p))
                continue;
            if (p.ValueKind == JsonValueKind.String)
            {
                value = p.GetString() ?? "";
                if (!string.IsNullOrWhiteSpace(value))
                    return true;
            }
        }

        value = "";
        return false;
    }

    private static bool TryGetDecimal(JsonElement el, string[] keys, out decimal value)
    {
        foreach (var k in keys)
        {
            if (!el.TryGetProperty(k, out var p))
                continue;

            if (p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out value))
                return true;

            if (p.ValueKind == JsonValueKind.String &&
                decimal.TryParse(p.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value))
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

            if (p.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(p.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out value))
                return true;

            if (p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var n))
            {
                value = n > 9_999_999_999
                    ? DateTimeOffset.FromUnixTimeMilliseconds(n)
                    : DateTimeOffset.FromUnixTimeSeconds(n);
                return true;
            }
        }

        value = default;
        return false;
    }
}

