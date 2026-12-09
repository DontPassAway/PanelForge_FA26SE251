using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

internal sealed class ChapterReadSessionConfiguration : IEntityTypeConfiguration<ChapterReadSession>
{
    public void Configure(EntityTypeBuilder<ChapterReadSession> builder)
    {
        builder.ToTable("chapter_read_sessions", t =>
        {
            t.HasCheckConstraint("ck_chapter_read_sessions_platform", "platform IN ('web','mobile')");
            t.HasCheckConstraint("ck_chapter_read_sessions_dwell", "dwell_seconds >= 0");
        });
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(s => s.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid").IsRequired();
        builder.Property(s => s.SeriesId).HasColumnName("series_id").HasColumnType("uuid").IsRequired();
        builder.Property(s => s.SessionKey).HasColumnName("session_key")
               .HasColumnType($"varchar({ChapterReadSession.MaxSessionKeyLength})").IsRequired();
        builder.Property(s => s.ViewerKey).HasColumnName("viewer_key")
               .HasColumnType($"varchar({ChapterView.MaxViewerKeyLength})").IsRequired();
        builder.Property(s => s.Language).HasColumnName("language").HasColumnType("varchar(8)").HasDefaultValue("vi").IsRequired();
        builder.Property(s => s.Platform).HasColumnName("platform").HasColumnType("varchar(10)").HasDefaultValue("web").IsRequired();
        builder.Property(s => s.MaxPageIndex).HasColumnName("max_page_index").HasColumnType("int").IsRequired();
        builder.Property(s => s.DwellSeconds).HasColumnName("dwell_seconds").HasColumnType("int").IsRequired();
        builder.Property(s => s.Completed).HasColumnName("completed").HasColumnType("boolean").IsRequired();
        builder.Property(s => s.StartedAt).HasColumnName("started_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(s => s.LastSeenAt).HasColumnName("last_seen_at").HasColumnType("timestamptz").IsRequired();

        // Mỗi phiên client một dòng cho một chương: flush tìm lại phiên theo cặp này để gộp beacon.
        builder.HasIndex(s => new { s.ChapterId, s.SessionKey }).IsUnique().HasDatabaseName("ux_chapter_read_sessions_chapter_session");
        // Dashboard lọc theo bộ truyện + kỳ.
        builder.HasIndex(s => new { s.SeriesId, s.StartedAt }).HasDatabaseName("ix_chapter_read_sessions_series_started_at");

        builder.HasOne<Chapter>().WithMany().HasForeignKey(s => s.ChapterId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Series>().WithMany().HasForeignKey(s => s.SeriesId).OnDelete(DeleteBehavior.Cascade);
    }
}
