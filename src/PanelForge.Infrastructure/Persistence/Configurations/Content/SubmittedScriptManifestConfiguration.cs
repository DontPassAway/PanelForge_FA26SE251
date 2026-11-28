using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

internal sealed class SubmittedScriptManifestConfiguration : IEntityTypeConfiguration<SubmittedScriptManifest>
{
    public void Configure(EntityTypeBuilder<SubmittedScriptManifest> builder)
    {
        builder.ToTable("submitted_script_manifests");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();

        builder.Property(m => m.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid").IsRequired();
        builder.Property(m => m.ScriptVersionId).HasColumnName("script_version_id").HasColumnType("uuid").IsRequired();
        builder.Property(m => m.ScriptContentHash).HasColumnName("script_content_hash").HasColumnType("varchar(64)").IsRequired();
        builder.Property(m => m.SubmittedByUserId).HasColumnName("submitted_by_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(m => m.BibleManifestJson).HasColumnName("bible_manifest_json").HasColumnType("jsonb").IsRequired();
        builder.Property(m => m.ManifestHash).HasColumnName("manifest_hash").HasColumnType("varchar(64)").IsRequired();

        builder.Property(m => m.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(m => m.CreatedBy).HasColumnName("created_by").HasColumnType("varchar(100)");
        builder.Property(m => m.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Property(m => m.UpdatedBy).HasColumnName("updated_by").HasColumnType("varchar(100)");

        // Append-only (BR-01): manifest không bao giờ bị xoá, kể cả xoá mềm
        builder.Ignore(m => m.IsDeleted);
        builder.Ignore(m => m.DeletedAt);
        builder.Ignore(m => m.DeletedBy);

        // Gate 1 đọc manifest mới nhất của (chương, phiên bản đã gửi)
        builder.HasIndex(m => new { m.ChapterId, m.ScriptVersionId, m.CreatedAt })
               .HasDatabaseName("ix_submitted_script_manifests_chapter_version");

        builder.HasOne<Chapter>().WithMany().HasForeignKey(m => m.ChapterId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ScriptVersion>().WithMany().HasForeignKey(m => m.ScriptVersionId).OnDelete(DeleteBehavior.Restrict);
    }
}
