using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Story;

internal sealed class ChapterSummaryConfiguration : IEntityTypeConfiguration<ChapterSummary>
{
    public void Configure(EntityTypeBuilder<ChapterSummary> b)
    {
        b.ToTable("chapter_summaries");
        b.HasKey(x => x.ChapterId);
        b.Property(x => x.ChapterId).HasColumnName("chapter_id").ValueGeneratedNever();
        b.Property(x => x.ScriptVersionId).HasColumnName("script_version_id");
        b.Property(x => x.Text).HasColumnName("text").HasMaxLength(2000).IsRequired();
        b.Property(x => x.Source).HasColumnName("source").HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.SourceSuggestionId).HasColumnName("source_suggestion_id");
        b.Property(x => x.UpdatedBy).HasColumnName("updated_by");
        b.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        b.Property(x => x.RowVersion).HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
        b.HasOne<Chapter>().WithMany().HasForeignKey(x => x.ChapterId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ScriptVersion>().WithMany().HasForeignKey(x => x.ScriptVersionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PanelForge.Domain.Entities.Ai.AiSuggestion>().WithMany().HasForeignKey(x => x.SourceSuggestionId).OnDelete(DeleteBehavior.Restrict);
    }
}
