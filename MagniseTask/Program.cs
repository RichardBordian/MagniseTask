using MagniseTask.Data;
using MagniseTask.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.Configure<FintachartsOptions>(builder.Configuration.GetSection("Fintacharts"));

builder.Services.AddDbContext<AppDbContext>(options =>
{
    var cs = builder.Configuration.GetConnectionString("AppDb");
    options.UseNpgsql(cs);
});

builder.Services.AddHealthChecks();

builder.Services.AddHttpClient();
builder.Services.AddSingleton<IPriceCache, PriceCache>();
builder.Services.AddSingleton<IFintachartsAuthTokenService, FintachartsAuthTokenService>();
builder.Services.AddSingleton<IFintachartsInstrumentService, FintachartsInstrumentService>();
builder.Services.AddSingleton<IFintachartsClient, FintachartsClient>();
builder.Services.AddHostedService<FintachartsRealtimeWorker>();

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();

app.MapHealthChecks("/health");

app.MapGet("/api/assets", async (AppDbContext db, CancellationToken ct) =>
{
    var assets = await db.Assets
        .AsNoTracking()
        .OrderBy(a => a.Symbol)
        .Select(a => new
        {
            a.Symbol,
            a.DisplayName,
            a.AssetType,
            a.Provider,
            a.Kind
        })
        .ToListAsync(ct);

    return Results.Ok(assets);
})
.WithName("GetAssets")
.WithOpenApi();

app.MapGet("/api/prices", async (
    string symbols,
    AppDbContext db,
    IFintachartsClient fintacharts,
    IPriceCache cache,
    CancellationToken ct) =>
{
    var requested = symbols
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    if (requested.Length == 0)
        return Results.BadRequest(new { error = "Query parameter 'symbols' is required (comma-separated)." });

    var supported = await db.Assets
        .AsNoTracking()
        .Where(a => requested.Contains(a.Symbol))
        .Select(a => a.Symbol)
        .ToListAsync(ct);

    var supportedSet = supported.ToHashSet(StringComparer.OrdinalIgnoreCase);
    var unsupported = requested.Where(s => !supportedSet.Contains(s)).OrderBy(s => s).ToArray();

    var results = new List<object>(supported.Count);
    foreach (var symbol in supported.OrderBy(s => s))
    {
        if (cache.TryGet(symbol, out var cached))
        {
            results.Add(new { symbol, price = cached.Price, updatedAt = cached.UpdatedAt });
            continue;
        }

        var latest = await fintacharts.GetLatestHistoricalPriceAsync(symbol, ct);
        if (latest is null)
        {
            results.Add(new { symbol, price = (decimal?)null, updatedAt = (DateTimeOffset?)null });
            continue;
        }

        results.Add(new { symbol, price = latest.Value.Price, updatedAt = latest.Value.UpdatedAt });
    }

    return Results.Ok(new
    {
        data = results,
        unsupported
    });
})
.WithName("GetPrices")
.WithOpenApi();

await DbBootstrapper.EnsureCreatedAndSeedAsync(app);

app.Run();