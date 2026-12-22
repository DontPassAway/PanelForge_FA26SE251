using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

internal sealed class ChapterConfiguration : IEntityTypeConfiguration<Chapter>
{
    public void Configure(EntityTypeBuilder<Chapter> builder)
    {
        builder.ToTable("chapters", t =>
            t.HasCheckConstraint("ck_chapters_target_page_count", "target_page_count BETWEEN 1 AND 100"));

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id)
               .HasColumnName("id")
               .HasColumnType("uuid")
               .ValueGeneratedNever();

        builder.Property(c => c.SeriesId)
               .HasColumnName("series_id")
               .HasColumnType("uuid")
               .IsRequired();
        builder.HasIndex(c => c.SeriesId)
               .HasDatabaseName("ix_chapters_series_id");

        builder.Property(c => c.ChapterNumber)
               .HasColumnName("chapter_number")
               .HasColumnType("numeric(8,2)")
               .IsRequired();

        // Chương đã xóa mềm không giữ chỗ số chương (Producer xóa rồi tạo lại chương N)
        builder.HasIndex(c => new { c.SeriesId, c.ChapterNumber })
               .IsUnique()
               .HasFilter("is_deleted = false")
               .HasDatabaseName("ix_chapters_series_number");

        builder.Property(c => c.Status)
               .HasColumnName("status")
               .HasColumnType("varchar(30)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<ChapterStatus>(v))
               .HasDefaultValue(ChapterStatus.PreProduction)
               .HasSentinel(ChapterStatus.PreProduction)
               .IsRequired();

        builder.Property(c => c.PublishedAt)
               .HasColumnName("published_at")
               .HasColumnType("timestamptz");

        builder.Property(c => c.ArchivedAt)
               .HasColumnName("archived_at")
               .HasColumnType("timestamptz");

        builder.Property(c => c.ArchivedById)
               .HasColumnName("archived_by");

        builder.Property(c => c.StatusBeforeArchive)
               .HasColumnName("status_before_archive")
               .HasColumnType("varchar(30)")
               .HasConversion(v => v.HasValue ? v.Value.ToString() : null, v => v == null ? null : Enum.Parse<ChapterStatus>(v));

        builder.Property(c => c.IsHandedOff)
               .HasColumnName("is_handed_off")
               .HasColumnType("boolean")
               .HasDefaultValue(false)
               .IsRequired();

        builder.Property(c => c.HandedOffAt)
               .HasColumnName("handed_off_at")
               .HasColumnType("timestamptz");

        builder.Property(c => c.HandedOffById)
               .HasColumnName("handed_off_by_id")
               .HasColumnType("uuid");


        // Public catalog (BR-23/24) lọc theo trạng thái Published
        builder.HasIndex(c => new { c.Status, c.SeriesId })
               .HasDatabaseName("ix_chapters_status_series");

        builder.Property(c => c.Title)
               .HasColumnName("title")
               .HasColumnType("varchar(500)");

        builder.Property(c => c.CoverImageSha256)
               .HasColumnName("cover_image_sha256")
               .HasColumnType("varchar(64)");

        // PG-3 (spec V3 §14): chương có sẵn lấy mặc định 20
        builder.Property(c => c.TargetPageCount)
               .HasColumnName("target_page_count")
               .HasColumnType("integer")
               .HasDefaultValue(Chapter.DefaultTargetPageCount)
               .IsRequired();

        // T1 (spec V3 §7.7)
        builder.Property(c => c.SourceChapterId).HasColumnName("source_chapter_id").HasColumnType("uuid");
        // COL-12: mỗi chương nguồn vào một Series Studio tối đa một lần
        builder.HasIndex(c => new { c.SeriesId, c.SourceChapterId }, "ux_chapters_series_source_chapter")
               .IsUnique()
               .HasFilter("source_chapter_id IS NOT NULL AND is_deleted = false");

        builder.Property(c => c.InStoryOrder)
               .HasColumnName("in_story_order")
               .HasColumnType("integer");

        builder.Property(c => c.StoryTimeLabel)
               .HasColumnName("story_time_label")
               .HasColumnType($"varchar({Chapter.StoryTimeLabelMaxLength})");

        // Chỉ đọc (không là concurrency token): lệnh lớp cốt truyện tự so token, các luồng chương khác không bị 409 thêm
        builder.Property(c => c.RowVersion)
               .HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate();

        builder.Property(c => c.Outline)
               .HasColumnName("outline")
               .HasColumnType("text");

        builder.Property(c => c.ScriptStatus)
               .HasColumnName("script_status")
               .HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<ScriptStatus>(v))
               .HasDefaultValue(ScriptStatus.Draft)
               .HasSentinel(ScriptStatus.Draft)
               .IsRequired();

        builder.Property(c => c.ScriptSubmittedAt)
               .HasColumnName("script_submitted_at")
               .HasColumnType("timestamptz");

        builder.Property(c => c.ScriptSubmittedById)
               .HasColumnName("script_submitted_by_id")
               .HasColumnType("uuid");

        builder.Property(c => c.LastSubmittedVersionId)
               .HasColumnName("last_submitted_version_id")
               .HasColumnType("uuid");

        builder.Property(c => c.PreviousSubmittedVersionId)
               .HasColumnName("previous_submitted_version_id")
               .HasColumnType("uuid");

        builder.Property(c => c.IsScriptFrozen)
               .HasColumnName("is_script_frozen")
               .HasColumnType("boolean")
               .HasDefaultValue(false)
               .IsRequired();

        builder.Property(c => c.ScriptFrozenAt)
               .HasColumnName("script_frozen_at")
               .HasColumnType("timestamptz");

        builder.Property(c => c.ScriptFrozenById)
               .HasColumnName("script_frozen_by_id")
               .HasColumnType("uuid");

        builder.Property(c => c.FrozenScriptVersionId)
               .HasColumnName("frozen_script_version_id")
               .HasColumnType("uuid");

        builder.Property(c => c.ScriptContentHash)
               .HasColumnName("script_content_hash")
               .HasColumnType("varchar(64)");

        builder.Property(c => c.TargetReleaseDate)
               .HasColumnName("target_release_date")
               .HasColumnType("date");

        builder.Property(c => c.VersionVector)
               .HasColumnName("version_vector")
               .HasColumnType("bigint")
               .HasDefaultValue(0L)
               .IsConcurrencyToken()
               .IsRequired();

        builder.Property(c => c.CreatedAt)
               .HasColumnName("created_at")
               .HasColumnType("timestamptz")
               .IsRequired();


        builder.HasMany(c => c.ScriptLines)
               .WithOne(l => l.Chapter)
               .HasForeignKey(l => l.ChapterId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(c => c.Pages)
               .WithOne(p => p.Chapter)
               .HasForeignKey(p => p.ChapterId)
               .OnDelete(DeleteBehavior.Cascade);
    }
}
