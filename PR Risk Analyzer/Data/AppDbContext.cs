using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using PR_Risk_Analyzer.Models;
using System.Text.Json;

namespace PR_Risk_Analyzer.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<RiskCard> RiskCards => Set<RiskCard>();
    public DbSet<RiskFactor> RiskFactors => Set<RiskFactor>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Reusable comparer for List<string> — required when using value converters
        var stringListComparer = new ValueComparer<List<string>>(
            (a, b) => a != null && b != null && a.SequenceEqual(b),
            v => v.Aggregate(0, (hash, s) => HashCode.Combine(hash, s.GetHashCode())),
            v => v.ToList());

        modelBuilder.Entity<RiskCard>(entity =>
        {
            entity.HasKey(e => e.Id);

            // Store list-of-string properties as JSON in a single text column
            entity.Property(e => e.ContextualInsights)
                  .HasConversion(
                      v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                      v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>())
                  .Metadata.SetValueComparer(stringListComparer);

            entity.Property(e => e.Suggestions)
                  .HasConversion(
                      v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                      v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>())
                  .Metadata.SetValueComparer(stringListComparer);

            entity.Property(e => e.SuggestedReviewers)
                  .HasConversion(
                      v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                      v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>())
                  .Metadata.SetValueComparer(stringListComparer);

            entity.Property(e => e.ChangedFiles)
                  .HasConversion(
                      v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                      v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>())
                  .Metadata.SetValueComparer(stringListComparer);

            entity.HasMany(e => e.RiskFactors)
                  .WithOne(rf => rf.RiskCard)
                  .HasForeignKey(rf => rf.RiskCardId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RiskFactor>(entity =>
        {
            entity.HasKey(e => e.Id);
        });
    }
}
