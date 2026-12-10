using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

internal sealed class PageTranslationReviewConfiguration : IEntityTypeConfiguration<PageTranslationReview>
{
    public void Configure(EntityTypeBuilder<PageTranslationReview> builder)
    {
        builder.ToTable("page_translation_reviews");

        builder.Property(x => x.RowVersion)
               .HasColumnName("xmin")
               .HasColumnType("xid")
               .ValueGeneratedOnAddOrUpdate()
               .IsConcurrencyToken();

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id)
               .HasColumnName("id")
               .HasColumnType("uuid")
               .ValueGeneratedNever();

        builder.Property(r => r.EditionId)
               .HasColumnName("edition_id")
               .HasColumnType("uuid")
               .IsRequired();

        builder.Property(r => r.ChapterId)
               .HasColumnName("chapter_id")
               .HasColumnType("uuid")
               .IsRequired();

        builder.Property(r => r.PageId)
               .HasColumnName("page_id")
               .HasColumnType("uuid")
               .IsRequired();

        builder.Property(r => r.LanguageCode)
               .HasColumnName("language_code")
               .HasColumnType("varchar(10)")
               .IsRequired();

        builder.Property(r => r.Status)
               .HasColumnName("status")
               .HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<PageTranslationStatus>(v))
               .HasDefaultValue(PageTranslationStatus.NotStarted)
               .IsRequired();

        builder.Property(r => r.SubmittedByUserId)
               .HasColumnName("submitted_by_user_id")
               .HasColumnType("uuid");

        builder.Property(r => r.SubmittedAt)
               .HasColumnName("submitted_at")
               .HasColumnType("timestamptz");

        builder.Property(r => r.SubmittedLayerFingerprint)
               .HasColumnName("submitted_layer_fingerprint")
               .HasMaxLength(64);

        builder.Property(r => r.SubmittedPageStreamVersion)
               .HasColumnName("submitted_page_stream_version");

        builder.Property(r => r.ReviewedByUserId)
               .HasColumnName("reviewed_by_user_id")
               .HasColumnType("uuid");

        builder.Property(r => r.ReviewedAt)
               .HasColumnName("reviewed_at")
               .HasColumnType("timestamptz");

        builder.Property(r => r.ReviewNote)
               .HasColumnName("review_note")
               .HasColumnType("text");

        builder.Property(r => r.AssigneeUserId)
               .HasColumnName("assignee_user_id")
               .HasColumnType("uuid");

        builder.Property(r => r.CreatedAt)
               .HasColumnName("created_at")
               .HasColumnType("timestamptz")
               .IsRequired();

        builder.Property(r => r.UpdatedAt)
               .HasColumnName("updated_at")
               .HasColumnType("timestamptz");

        builder.Property(r => r.CreatedBy)
               .HasColumnName("created_by")
               .HasColumnType("text");

        builder.Property(r => r.UpdatedBy)
               .HasColumnName("updated_by")
               .HasColumnType("text");

        builder.Property(r => r.IsDeleted)
               .HasColumnName("is_deleted")
               .HasColumnType("boolean")
               .HasDefaultValue(false)
               .IsRequired();

        builder.Property(r => r.DeletedAt)
               .HasColumnName("deleted_at")
               .HasColumnType("timestamptz");

        builder.Property(r => r.DeletedBy)
               .HasColumnName("deleted_by")
               .HasColumnType("text");

        builder.HasIndex(r => new { r.EditionId, r.PageId })
               .IsUnique()
               .HasDatabaseName("uq_page_translation_review");

        builder.HasIndex(r => r.ChapterId)
               .HasDatabaseName("ix_page_translation_reviews_chapter_id");

        builder.HasIndex(r => r.PageId)
               .HasDatabaseName("ix_page_translation_reviews_page_id");

        builder.HasIndex(r => r.AssigneeUserId)
               .HasDatabaseName("ix_page_translation_reviews_assignee_user_id");

        builder.HasOne(r => r.Edition)
               .WithMany(e => e.PageReviews)
               .HasForeignKey(r => r.EditionId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(r => r.Page)
               .WithMany()
               .HasForeignKey(r => r.PageId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(r => r.SubmittedByUser)
               .WithMany()
               .HasForeignKey(r => r.SubmittedByUserId)
               .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(r => r.ReviewedByUser)
               .WithMany()
               .HasForeignKey(r => r.ReviewedByUserId)
               .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(r => r.AssigneeUser)
               .WithMany()
               .HasForeignKey(r => r.AssigneeUserId)
               .OnDelete(DeleteBehavior.SetNull);
    }
}
