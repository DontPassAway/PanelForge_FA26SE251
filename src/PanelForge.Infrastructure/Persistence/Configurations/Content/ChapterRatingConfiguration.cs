using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

internal sealed class ChapterRatingConfiguration : IEntityTypeConfiguration<ChapterRating>
{
    public void Configure(EntityTypeBuilder<ChapterRating> builder)
    {
        builder.ToTable("chapter_ratings", t => t.HasCheckConstraint("ck_chapter_ratings_stars", "stars BETWEEN 1 AND 5"));

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(r => r.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid").IsRequired();
        builder.Property(r => r.SeriesId).HasColumnName("series_id").HasColumnType("uuid").IsRequired();
        builder.Property(r => r.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(r => r.Stars).HasColumnName("stars").HasColumnType("int").IsRequired();
        builder.Property(r => r.Language).HasColumnName("language").HasColumnType("varchar(8)").HasDefaultValue("vi").IsRequired();
        builder.Property(r => r.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(r => r.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Property(r => r.IsDeleted).HasColumnName("is_deleted").HasColumnType("boolean").HasDefaultValue(false).IsRequired();

        // Mỗi độc giả một đánh giá cho một chương.
        builder.HasIndex(r => new { r.ChapterId, r.UserId })
               .IsUnique()
               .HasFilter("is_deleted = false")
               .HasDatabaseName("ix_chapter_ratings_chapter_user");
        builder.HasIndex(r => r.SeriesId).HasDatabaseName("ix_chapter_ratings_series_id");

        builder.HasOne<Chapter>().WithMany().HasForeignKey(r => r.ChapterId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Series>().WithMany().HasForeignKey(r => r.SeriesId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
