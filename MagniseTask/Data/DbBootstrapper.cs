using MagniseTask.Models;
using Microsoft.EntityFrameworkCore;

namespace MagniseTask.Data;

public static class DbBootstrapper
{
    public static async Task EnsureCreatedAndSeedAsync(WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cfg = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        await db.Database.EnsureCreatedAsync();

        var configured = cfg.GetSection("SupportedAssets").Get<List<SeedAsset>>() ?? [];
        if (configured.Count == 0)
            return;

        var existingSymbols = await db.Assets.AsNoTracking().Select(a => a.Symbol).ToListAsync();
        var existingSet = existingSymbols.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var toAdd = configured
            .Where(a => !string.IsNullOrWhiteSpace(a.Symbol))
            .Where(a => !existingSet.Contains(a.Symbol))
            .Select(a => new Asset
            {
                Symbol = a.Symbol.Trim(),
                DisplayName = string.IsNullOrWhiteSpace(a.DisplayName) ? a.Symbol.Trim() : a.DisplayName.Trim(),
                AssetType = string.IsNullOrWhiteSpace(a.AssetType) ? "Unknown" : a.AssetType.Trim(),
                Provider = string.IsNullOrWhiteSpace(a.Provider) ? "oanda" : a.Provider.Trim(),
                Kind = string.IsNullOrWhiteSpace(a.Kind) ? "forex" : a.Kind.Trim(),
                InstrumentId = string.IsNullOrWhiteSpace(a.InstrumentId) ? null : a.InstrumentId.Trim()
            })
            .ToList();

        if (toAdd.Count == 0)
            return;

        db.Assets.AddRange(toAdd);
        await db.SaveChangesAsync();
    }

    private sealed record SeedAsset(string Symbol, string DisplayName, string AssetType, string Provider, string Kind, string? InstrumentId);
}

