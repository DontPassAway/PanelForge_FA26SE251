using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

/// <summary>GAP-03: tên / giới thiệu bộ truyện theo ấn bản ngôn ngữ — mỗi (series, ngôn ngữ) một dòng.</summary>
internal sealed class SeriesLocalizationConfiguration : IEntityTypeConfiguration<SeriesLocalization>
{
    public void Configure(EntityTypeBuilder<SeriesLocalization> builder)
    {
        builder.ToTable("series_localizations");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(e => e.SeriesId).HasColumnName("series_id").HasColumnType("uuid").IsRequired();
        builder.Property(e => e.LanguageCode).HasColumnName("language_code").HasColumnType("varchar(10)").IsRequired();
        builder.Property(e => e.Title).HasColumnName("title")
            .HasColumnType($"varchar({SeriesLocalization.MaxTitleLength})").IsRequired();
        builder.Property(e => e.Synopsis).HasColumnName("synopsis").HasColumnType("text");
        builder.Property(e => e.CoverImageSha256).HasColumnName("cover_image_sha256").HasColumnType("varchar(64)");

        builder.HasIndex(e => new { e.SeriesId, e.LanguageCode })
            .IsUnique()
            .HasDatabaseName("uq_series_localizations_series_language");

        builder.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Property(e => e.CreatedBy).HasColumnName("created_by").HasColumnType("text");
        builder.Property(e => e.UpdatedBy).HasColumnName("updated_by").HasColumnType("text");
        builder.Property(e => e.IsDeleted).HasColumnName("is_deleted").HasColumnType("boolean").HasDefaultValue(false).IsRequired();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at").HasColumnType("timestamptz");
        builder.Property(e => e.DeletedBy).HasColumnName("deleted_by").HasColumnType("text");

        builder.HasOne(e => e.Series)
            .WithMany()
            .HasForeignKey(e => e.SeriesId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
