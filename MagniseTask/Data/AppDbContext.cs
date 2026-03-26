using MagniseTask.Models;
using Microsoft.EntityFrameworkCore;

namespace MagniseTask.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<AssetPrice> AssetPrices => Set<AssetPrice>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Asset>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Symbol).HasMaxLength(64).IsRequired();
            b.Property(x => x.DisplayName).HasMaxLength(256).IsRequired();
            b.Property(x => x.AssetType).HasMaxLength(64).IsRequired();
            b.Property(x => x.Provider).HasMaxLength(64).IsRequired();
            b.Property(x => x.Kind).HasMaxLength(64).IsRequired();
            b.Property(x => x.InstrumentId).HasMaxLength(128);
            b.HasIndex(x => x.Symbol).IsUnique();
        });

        modelBuilder.Entity<AssetPrice>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.AssetId).IsRequired();
            b.Property(x => x.Price).HasPrecision(18, 8).IsRequired();
            b.Property(x => x.UpdatedAt).IsRequired();
            b.HasIndex(x => new { x.AssetId, x.UpdatedAt });

            b.HasOne(x => x.Asset)
                .WithMany()
                .HasForeignKey(x => x.AssetId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}

