using Microsoft.EntityFrameworkCore;

namespace Udir.Chatbot.Ingestion.Data;

public sealed class IngestionDbContext(DbContextOptions<IngestionDbContext> options) : DbContext(options)
{
    public DbSet<IngestionJob> Jobs => Set<IngestionJob>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<IngestionJob>(entity =>
        {
            entity.Property(job => job.SourceType).HasConversion<string>().HasMaxLength(16);
            entity.Property(job => job.Status).HasConversion<string>().HasMaxLength(16);
            entity.HasIndex(job => job.Status);
        });
    }
}
