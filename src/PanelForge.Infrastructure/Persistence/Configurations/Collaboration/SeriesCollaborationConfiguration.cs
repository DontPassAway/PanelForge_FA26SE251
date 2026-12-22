using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Collaboration;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Collaboration;

internal sealed class SeriesCollaborationConfiguration : IEntityTypeConfiguration<SeriesCollaboration>
{
    public void Configure(EntityTypeBuilder<SeriesCollaboration> builder)
    {
        builder.ToTable("series_collaborations");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(c => c.RowVersion)
               .HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        builder.Property(c => c.SourceSeriesId).HasColumnName("source_series_id").HasColumnType("uuid").IsRequired();
        builder.HasOne<Series>().WithMany().HasForeignKey(c => c.SourceSeriesId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(c => c.StudioWorkspaceId).HasColumnName("studio_workspace_id").HasColumnType("uuid").IsRequired();
        builder.HasOne<StudioWorkspace>().WithMany().HasForeignKey(c => c.StudioWorkspaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(c => c.StudioWorkspaceId).HasDatabaseName("ix_series_collaborations_studio_workspace_id");
        builder.Property(c => c.ProposedByUserId).HasColumnName("proposed_by_user_id").HasColumnType("uuid").IsRequired();
        builder.HasIndex(c => c.ProposedByUserId).HasDatabaseName("ix_series_collaborations_proposed_by_user_id");

        builder.Property(c => c.Status)
               .HasColumnName("status")
               .HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<SeriesCollaborationStatus>(v))
               .IsRequired();
        // COL-06: một nguyên tác tối đa một hợp tác Pending hoặc Active, kể cả khi hai request chạy song song
        builder.HasIndex(c => c.SourceSeriesId, "ux_series_collaborations_source_open")
               .IsUnique()
               .HasFilter("status IN ('Pending', 'Active') AND is_deleted = false");

        builder.Property(c => c.Message).HasColumnName("message").HasColumnType($"varchar({SeriesCollaboration.MessageMaxLength})");
        builder.Property(c => c.TermsAcceptedAt).HasColumnName("terms_accepted_at").IsRequired();
        builder.Property(c => c.DeclineReason).HasColumnName("decline_reason").HasColumnType($"varchar({SeriesCollaboration.ReasonMaxLength})");
        builder.Property(c => c.RespondedAt).HasColumnName("responded_at");
        builder.Property(c => c.RespondedByUserId).HasColumnName("responded_by_user_id").HasColumnType("uuid");
        builder.Property(c => c.StudioSeriesId).HasColumnName("studio_series_id").HasColumnType("uuid");
        builder.HasOne<Series>().WithMany().HasForeignKey(c => c.StudioSeriesId).OnDelete(DeleteBehavior.SetNull);

        builder.OwnsMany(c => c.Samples, s =>
        {
            s.ToTable("series_collaboration_samples");
            s.WithOwner().HasForeignKey("CollaborationId");
            s.Property<Guid>("CollaborationId").HasColumnName("collaboration_id").HasColumnType("uuid");
            s.HasKey("CollaborationId", nameof(SeriesCollaborationSample.ChapterId));
            s.Property(x => x.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid");
            s.Property(x => x.ScriptVersionId).HasColumnName("script_version_id").HasColumnType("uuid");
        });
    }
}
