namespace MagniseTask.Models;

public sealed class Asset
{
    public long Id { get; set; }
    public required string Symbol { get; set; }
    public required string DisplayName { get; set; }
    public required string AssetType { get; set; }

    public string Provider { get; set; } = "oanda";
    public string Kind { get; set; } = "forex";
    public string? InstrumentId { get; set; }
}

