using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

/// <summary>Spec V2.6 §6.1.4 <c>chapter_readership_metrics</c> (+ <c>tracked_sessions</c> làm mẫu số tỷ lệ đọc hết).</summary>
internal sealed class ChapterReadershipMetricConfiguration : IEntityTypeConfiguration<ChapterReadershipMetric>
{
    public void Configure(EntityTypeBuilder<ChapterReadershipMetric> builder)
    {
        builder.ToTable("chapter_readership_metrics");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(m => m.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid").IsRequired();
        builder.Property(m => m.SeriesId).HasColumnName("series_id").HasColumnType("uuid").IsRequired();
        builder.Property(m => m.LanguageCode).HasColumnName("language_code").HasColumnType("varchar(10)").IsRequired();
        builder.Property(m => m.TotalViews).HasColumnName("total_views").HasColumnType("bigint").HasDefaultValue(0L).IsRequired();
        builder.Property(m => m.UniqueReaders).HasColumnName("unique_readers").HasColumnType("bigint").HasDefaultValue(0L).IsRequired();
        builder.Property(m => m.TrackedSessions).HasColumnName("tracked_sessions").HasColumnType("bigint").HasDefaultValue(0L).IsRequired();
        builder.Property(m => m.CompletedReads).HasColumnName("completed_reads").HasColumnType("bigint").HasDefaultValue(0L).IsRequired();
        builder.Property(m => m.CompletionRate).HasColumnName("completion_rate").HasColumnType("numeric(5,2)").HasDefaultValue(0m).IsRequired();
        builder.Property(m => m.AvgReadingTimeSeconds).HasColumnName("avg_reading_time_seconds").HasColumnType("int").HasDefaultValue(0).IsRequired();
        builder.Property(m => m.WebViews).HasColumnName("web_views").HasColumnType("bigint").HasDefaultValue(0L).IsRequired();
        builder.Property(m => m.MobileViews).HasColumnName("mobile_views").HasColumnType("bigint").HasDefaultValue(0L).IsRequired();
        builder.Property(m => m.RatingScore).HasColumnName("rating_score").HasColumnType("numeric(3,2)").HasDefaultValue(0m).IsRequired();
        builder.Property(m => m.TotalRatings).HasColumnName("total_ratings").HasColumnType("int").HasDefaultValue(0).IsRequired();
        builder.Property(m => m.LastSyncedAt).HasColumnName("last_synced_at").HasColumnType("timestamptz").IsRequired();

        builder.HasIndex(m => new { m.ChapterId, m.LanguageCode }).IsUnique().HasDatabaseName("uq_chapter_readership");
        builder.HasIndex(m => new { m.SeriesId, m.ChapterId }).HasDatabaseName("idx_readership_series_chapter");

        builder.HasOne<Chapter>().WithMany().HasForeignKey(m => m.ChapterId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Series>().WithMany().HasForeignKey(m => m.SeriesId).OnDelete(DeleteBehavior.Cascade);
    }
}
