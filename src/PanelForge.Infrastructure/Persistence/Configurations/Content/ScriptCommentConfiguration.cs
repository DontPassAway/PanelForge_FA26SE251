using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

internal sealed class ScriptCommentConfiguration : IEntityTypeConfiguration<ScriptComment>
{
    public void Configure(EntityTypeBuilder<ScriptComment> builder)
    {
        builder.ToTable("script_comments");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();

        builder.Property(c => c.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid").IsRequired();
        builder.HasIndex(c => c.ChapterId).HasDatabaseName("ix_script_comments_chapter_id");
        builder.HasOne<Chapter>().WithMany().HasForeignKey(c => c.ChapterId).OnDelete(DeleteBehavior.Cascade);

        builder.Property(c => c.ScriptLineId).HasColumnName("script_line_id").HasColumnType("uuid");
        builder.Property(c => c.QuotedText).HasColumnName("quoted_text").HasColumnType("text");
        builder.Property(c => c.Body)
               .HasColumnName("body")
               .HasColumnType($"varchar({ScriptComment.MaxBodyLength})")
               .IsRequired();
        builder.Property(c => c.AuthorUserId).HasColumnName("author_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(c => c.ResolvedAt).HasColumnName("resolved_at").HasColumnType("timestamptz");
        builder.Property(c => c.ResolvedById).HasColumnName("resolved_by_id").HasColumnType("uuid");
        builder.Property(c => c.Resolution)
               .HasColumnName("resolution")
               .HasColumnType("varchar(20)")
               .HasConversion(
                   v => v.HasValue ? v.Value.ToString() : null,
                   v => !string.IsNullOrEmpty(v) ? Enum.Parse<ScriptCommentResolution>(v) : null);
        builder.Property(c => c.ResolutionReply)
               .HasColumnName("resolution_reply")
               .HasColumnType($"varchar({ScriptComment.MaxReplyLength})");
        builder.Property(c => c.WithdrawnAt).HasColumnName("withdrawn_at").HasColumnType("timestamptz");

        builder.Property(c => c.ScriptVersionId).HasColumnName("script_version_id").HasColumnType("uuid").IsRequired();
        builder.Property(c => c.ResolvedInVersionId).HasColumnName("resolved_in_version_id").HasColumnType("uuid");
        builder.Property(c => c.ReopenCount).HasColumnName("reopen_count").IsRequired();
        builder.Property(c => c.ReopenReason)
               .HasColumnName("reopen_reason")
               .HasColumnType($"varchar({ScriptComment.MaxReplyLength})");
        builder.Property(c => c.ReopenedAt).HasColumnName("reopened_at").HasColumnType("timestamptz");
        builder.Property(c => c.PreviousResolvedById).HasColumnName("previous_resolved_by_id").HasColumnType("uuid");
        builder.Property(c => c.PreviousResolution)
               .HasColumnName("previous_resolution")
               .HasColumnType("varchar(20)")
               .HasConversion(
                   v => v.HasValue ? v.Value.ToString() : null,
                   v => !string.IsNullOrEmpty(v) ? Enum.Parse<ScriptCommentResolution>(v) : null);
        builder.Property(c => c.PreviousResolutionReply)
               .HasColumnName("previous_resolution_reply")
               .HasColumnType($"varchar({ScriptComment.MaxReplyLength})");
        builder.Property(c => c.UnresolvedAtFreezeAt).HasColumnName("unresolved_at_freeze_at").HasColumnType("timestamptz");
        builder.Ignore(c => c.Status);
        builder.Ignore(c => c.IsAwaitingWriter);

        builder.Property(c => c.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Ignore(c => c.IsResolved);
        builder.Ignore(c => c.IsClosed);
        builder.Ignore(c => c.IsWithdrawn);
    }
}
