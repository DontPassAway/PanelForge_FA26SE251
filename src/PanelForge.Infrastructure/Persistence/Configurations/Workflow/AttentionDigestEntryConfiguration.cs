using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Workflow;

internal sealed class AttentionDigestEntryConfiguration : IEntityTypeConfiguration<AttentionDigestEntry>
{
    public void Configure(EntityTypeBuilder<AttentionDigestEntry> builder)
    {
        builder.ToTable("attention_digest_entries");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Kind)
               .HasColumnName("kind")
               .HasColumnType("varchar(40)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<AttentionKind>(v))
               .IsRequired();
        builder.Property(x => x.Title).HasColumnName("title").HasColumnType("varchar(200)").IsRequired();
        builder.Property(x => x.Message).HasColumnName("message").HasColumnType("text").IsRequired();
        builder.Property(x => x.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid");
        builder.Property(x => x.SeriesId).HasColumnName("series_id").HasColumnType("uuid");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.SentAt).HasColumnName("sent_at").HasColumnType("timestamptz");

        builder.HasIndex(x => new { x.UserId, x.SentAt })
               .HasDatabaseName("ix_attention_digest_entries_user_sent");
    }
}
