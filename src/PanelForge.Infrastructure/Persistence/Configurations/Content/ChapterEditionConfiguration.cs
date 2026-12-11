using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

internal sealed class ChapterEditionConfiguration : IEntityTypeConfiguration<ChapterEdition>
{
    public void Configure(EntityTypeBuilder<ChapterEdition> builder)
    {
        builder.ToTable("chapter_editions");

        builder.Property(e => e.RowVersion)
               .HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id)
               .HasColumnName("id")
               .HasColumnType("uuid")
               .ValueGeneratedNever();

        builder.Property(e => e.ChapterId)
               .HasColumnName("chapter_id")
               .HasColumnType("uuid")
               .IsRequired();

        builder.Property(e => e.LanguageCode)
               .HasColumnName("language_code")
               .HasColumnType("varchar(10)")
               .IsRequired();

        builder.HasIndex(e => new { e.ChapterId, e.LanguageCode })
               .IsUnique()
               .HasDatabaseName("uq_chapter_edition");

        builder.Property(e => e.Status)
               .HasColumnName("status")
               .HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<EditionStatus>(v))
               .HasDefaultValue(EditionStatus.Draft)
               .IsRequired();

        builder.Property(e => e.IsPaid)
               .HasColumnName("is_paid")
               .HasColumnType("boolean")
               .HasDefaultValue(false)
               .IsRequired();

        builder.Property(e => e.PriceVnd)
               .HasColumnName("price_vnd")
               .HasColumnType("numeric(12,2)")
               .HasDefaultValue(0m)
               .IsRequired();

        builder.Property(e => e.FreePreviewPages)
               .HasColumnName("free_preview_pages")
               .HasColumnType("int")
               .HasDefaultValue(0)
               .IsRequired();

        builder.Property(e => e.MonetizationConfiguredAt)
               .HasColumnName("monetization_configured_at")
               .HasColumnType("timestamptz");

        builder.Property(e => e.MonetizationConfiguredById)
               .HasColumnName("monetization_configured_by_id")
               .HasColumnType("uuid");

        builder.Ignore(e => e.IsMonetizationConfigured);

        // BR-33: Free = giá 0; giá và N không âm (schema §6.1.5).
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_chapter_editions_free_has_no_price", "is_paid OR price_vnd = 0");
            t.HasCheckConstraint("ck_chapter_editions_price_non_negative", "price_vnd >= 0");
            t.HasCheckConstraint("ck_chapter_editions_preview_non_negative", "free_preview_pages >= 0");
        });

        builder.Property(e => e.CurrentSnapshotId)
               .HasColumnName("current_snapshot_id")
               .HasColumnType("uuid");

        builder.Property(e => e.TranslatorUserId)
               .HasColumnName("translator_user_id")
               .HasColumnType("uuid");

        builder.Property(e => e.ApprovedAt)
               .HasColumnName("approved_at")
               .HasColumnType("timestamptz");

        builder.Property(e => e.ApprovedById)
               .HasColumnName("approved_by")
               .HasColumnType("uuid");

        builder.Property(e => e.PublishedAt)
               .HasColumnName("published_at")
               .HasColumnType("timestamptz");

        builder.Property(e => e.Version)
               .HasColumnName("version")
               .HasColumnType("bigint")
               .HasDefaultValue(0L)
               .IsRequired();

        builder.Property(e => e.CreatedAt)
               .HasColumnName("created_at")
               .HasColumnType("timestamptz")
               .IsRequired();

        builder.Property(e => e.UpdatedAt)
               .HasColumnName("updated_at")
               .HasColumnType("timestamptz");

        builder.Property(e => e.CreatedBy)
               .HasColumnName("created_by")
               .HasColumnType("text");

        builder.Property(e => e.UpdatedBy)
               .HasColumnName("updated_by")
               .HasColumnType("text");

        builder.Property(e => e.IsDeleted)
               .HasColumnName("is_deleted")
               .HasColumnType("boolean")
               .HasDefaultValue(false)
               .IsRequired();

        builder.Property(e => e.DeletedAt)
               .HasColumnName("deleted_at")
               .HasColumnType("timestamptz");

        builder.Property(e => e.DeletedBy)
               .HasColumnName("deleted_by")
               .HasColumnType("text");

        builder.HasOne(e => e.Chapter)
               .WithMany(c => c.Editions)
               .HasForeignKey(e => e.ChapterId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(e => e.CurrentSnapshot)
               .WithMany()
               .HasForeignKey(e => e.CurrentSnapshotId)
               .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(e => e.TranslatorUser)
               .WithMany()
               .HasForeignKey(e => e.TranslatorUserId)
               .OnDelete(DeleteBehavior.SetNull);

        // BR-34: ấn bản dịch rẽ nhánh — người mở, người làm, snapshot bản gốc
        builder.Property(e => e.OpenedAt).HasColumnName("opened_at").HasColumnType("timestamptz");
        builder.Property(e => e.OpenedById).HasColumnName("opened_by_id").HasColumnType("uuid");
        builder.Property(e => e.AssigneeUserId).HasColumnName("assignee_user_id").HasColumnType("uuid");
        builder.Property(e => e.DueDate).HasColumnName("due_date").HasColumnType("timestamp with time zone");
        builder.Property(e => e.BaseSnapshotId).HasColumnName("base_snapshot_id").HasColumnType("uuid");
        builder.Property(e => e.IsSourceOutdated).HasColumnName("is_source_outdated").HasDefaultValue(false).IsRequired();
        builder.Property(e => e.LastReviewComment).HasColumnName("last_review_comment").HasColumnType("text");
        // GAP-03: tên chương theo ngôn ngữ ấn bản (null = dùng chapters.title)
        builder.Property(e => e.LocalizedTitle).HasColumnName("localized_title")
               .HasColumnType($"varchar({ChapterEdition.MaxLocalizedTitleLength})");
        builder.Ignore(e => e.IsOpened);
        // IMP-6.1/6.2: bàn giao và trả lại theo từng ấn bản
        builder.Property(e => e.HandedOverAt).HasColumnName("handed_over_at").HasColumnType("timestamptz");
        builder.Property(e => e.HandedOverById).HasColumnName("handed_over_by").HasColumnType("uuid");
        builder.Property(e => e.SentBackAt).HasColumnName("sent_back_at").HasColumnType("timestamptz");
        builder.Property(e => e.SentBackById).HasColumnName("sent_back_by").HasColumnType("uuid");
        builder.Property(e => e.SendBackReason).HasColumnName("send_back_reason").HasColumnType("text");
        builder.Ignore(e => e.IsHandedOver);
        builder.HasIndex(e => e.AssigneeUserId).HasDatabaseName("ix_chapter_editions_assignee_user_id");

        builder.HasOne(e => e.AssigneeUser)
               .WithMany()
               .HasForeignKey(e => e.AssigneeUserId)
               .OnDelete(DeleteBehavior.SetNull);
    }
}
