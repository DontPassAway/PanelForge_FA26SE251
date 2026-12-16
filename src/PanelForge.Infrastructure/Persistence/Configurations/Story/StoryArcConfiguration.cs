using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Story;

internal sealed class StoryArcConfiguration : IEntityTypeConfiguration<StoryArc>
{
    public void Configure(EntityTypeBuilder<StoryArc> builder)
    {
        builder.ToTable("story_arcs");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(a => a.RowVersion)
               .HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        builder.Property(a => a.SeriesId).HasColumnName("series_id").HasColumnType("uuid").IsRequired();
        builder.HasOne<Series>().WithMany().HasForeignKey(a => a.SeriesId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(a => a.SeriesId).HasDatabaseName("ix_story_arcs_series_id");

        builder.Property(a => a.Title).HasColumnName("title").HasColumnType($"varchar({StoryArc.TitleMaxLength})").IsRequired();
        // Không unique (series_id, order): sắp lại cập nhật từng dòng, unique sẽ va giữa chừng
        builder.Property(a => a.Order).HasColumnName("sort_order").HasColumnType("integer").IsRequired();
        builder.Property(a => a.Goal).HasColumnName("goal").HasColumnType($"varchar({StoryArc.GoalMaxLength})");
        builder.Property(a => a.Status)
               .HasColumnName("status")
               .HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<StoryArcStatus>(v))
               .IsRequired();
        builder.Property(a => a.ReopenReason).HasColumnName("reopen_reason").HasColumnType($"varchar({StoryArc.ReasonMaxLength})");
    }
}

internal sealed class StoryArcChapterConfiguration : IEntityTypeConfiguration<StoryArcChapter>
{
    public void Configure(EntityTypeBuilder<StoryArcChapter> builder)
    {
        builder.ToTable("story_arc_chapters");
        builder.HasKey(x => new { x.StoryArcId, x.ChapterId });
        builder.Property(x => x.StoryArcId).HasColumnName("arc_id").HasColumnType("uuid");
        builder.Property(x => x.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid");
        builder.HasOne<StoryArc>().WithMany().HasForeignKey(x => x.StoryArcId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Chapter>().WithMany().HasForeignKey(x => x.ChapterId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.ChapterId).HasDatabaseName("ix_story_arc_chapters_chapter_id");
    }
}
