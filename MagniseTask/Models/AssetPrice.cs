namespace MagniseTask.Models;

public sealed class AssetPrice
{
    public long Id { get; set; }

    public long AssetId { get; set; }
    public Asset? Asset { get; set; }

    public decimal Price { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

