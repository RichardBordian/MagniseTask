namespace MagniseTask.Services;

public interface IPriceCache
{
    bool TryGet(string symbol, out PriceSnapshot snapshot);
    void Upsert(string symbol, PriceSnapshot snapshot);
}

public readonly record struct PriceSnapshot(decimal Price, DateTimeOffset UpdatedAt);

public sealed class PriceCache : IPriceCache
{
    private readonly Dictionary<string, PriceSnapshot> _prices = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public bool TryGet(string symbol, out PriceSnapshot snapshot)
    {
        lock (_lock)
        {
            return _prices.TryGetValue(symbol, out snapshot);
        }
    }

    public void Upsert(string symbol, PriceSnapshot snapshot)
    {
        lock (_lock)
        {
            _prices[symbol] = snapshot;
        }
    }
}

