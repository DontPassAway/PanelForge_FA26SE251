using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;

namespace PanelForge.Infrastructure.Persistence.Configurations.Story;

internal sealed class StoryRevisionConfiguration : IEntityTypeConfiguration<StoryRevision>
{
    public void Configure(EntityTypeBuilder<StoryRevision> builder)
    {
        builder.ToTable("story_revisions");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.TargetType).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.SnapshotJson).HasColumnType("jsonb");
        builder.HasIndex(x => new { x.SeriesId, x.TargetType, x.TargetId, x.ChangedAt });
        builder.HasOne<Series>().WithMany().HasForeignKey(x => x.SeriesId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StoryRevision>().WithMany().HasForeignKey(x => x.RevertOfRevisionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class StoryCommentConfiguration : IEntityTypeConfiguration<StoryComment>
{
    public void Configure(EntityTypeBuilder<StoryComment> builder)
    {
        builder.ToTable("story_comments");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.TargetType).HasConversion<string>().HasMaxLength(16);
        builder.HasIndex(x => new { x.SeriesId, x.TargetType, x.TargetId, x.CreatedAt });
        builder.HasOne<Series>().WithMany().HasForeignKey(x => x.SeriesId);
        builder.HasOne<StoryComment>().WithMany().HasForeignKey(x => x.ParentCommentId).OnDelete(DeleteBehavior.Restrict);
    }
}
