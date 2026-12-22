using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Workflow;

namespace PanelForge.Infrastructure.Persistence.Configurations.Workflow;

internal sealed class AttentionItemConfiguration : IEntityTypeConfiguration<AttentionItem>
{
    internal const string OpenIndex = "ux_attention_items_open_subject";

    public void Configure(EntityTypeBuilder<AttentionItem> b)
    {
        b.ToTable("attention_items");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.WorkspaceId).HasColumnName("workspace_id");
        b.Property(x => x.SeriesId).HasColumnName("series_id");
        b.Property(x => x.ChapterId).HasColumnName("chapter_id");
        b.Property(x => x.Kind).HasColumnName("kind").HasConversion<string>();
        b.Property(x => x.SubjectType).HasColumnName("subject_type");
        b.Property(x => x.SubjectId).HasColumnName("subject_id");
        b.Property(x => x.Severity).HasColumnName("severity").HasConversion<string>();
        b.Property(x => x.DetectedAt).HasColumnName("detected_at");
        b.Property(x => x.LastNotifiedAt).HasColumnName("last_notified_at");
        b.Property(x => x.NotifyCount).HasColumnName("notify_count").IsConcurrencyToken();
        b.Property(x => x.ResolvedAt).HasColumnName("resolved_at").IsConcurrencyToken();
        b.Property(x => x.ResolvedByUserId).HasColumnName("resolved_by_user_id");
        b.Property(x => x.Resolution).HasColumnName("resolution").HasMaxLength(200);
        b.HasIndex(x => new { x.Kind, x.SubjectType, x.SubjectId }).IsUnique()
            .HasDatabaseName(OpenIndex).HasFilter("resolved_at IS NULL");
        b.HasIndex(x => new { x.WorkspaceId, x.ResolvedAt }).HasDatabaseName("ix_attention_items_workspace_resolved");
    }
}