using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

internal sealed class EditionBalloonChangeRequestConfiguration : IEntityTypeConfiguration<EditionBalloonChangeRequest>
{
    public void Configure(EntityTypeBuilder<EditionBalloonChangeRequest> builder)
    {
        builder.ToTable("edition_balloon_change_requests", t => t.HasCheckConstraint(
            "ck_edition_balloon_change_requests_one_target",
            "(element_id IS NULL) <> (source_element_id IS NULL)"));

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(r => r.EditionId).HasColumnName("edition_id").HasColumnType("uuid").IsRequired();
        builder.Property(r => r.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid").IsRequired();
        builder.Property(r => r.PageId).HasColumnName("page_id").HasColumnType("uuid").IsRequired();
        builder.Property(r => r.LanguageCode).HasColumnName("language_code").HasColumnType("varchar(10)").IsRequired();
        builder.Property(r => r.ElementId).HasColumnName("element_id").HasColumnType("uuid");
        builder.Property(r => r.SourceElementId).HasColumnName("source_element_id").HasColumnType("uuid");
        builder.Property(r => r.Comment).HasColumnName("comment").HasColumnType("text").IsRequired();
        builder.Property(r => r.RequestedByUserId).HasColumnName("requested_by_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(r => r.ResolvedAt).HasColumnName("resolved_at").HasColumnType("timestamptz");
        builder.Property(r => r.ResolvedByUserId).HasColumnName("resolved_by_user_id").HasColumnType("uuid");
        builder.Property(r => r.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(r => r.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Property(r => r.CreatedBy).HasColumnName("created_by").HasColumnType("text");
        builder.Property(r => r.UpdatedBy).HasColumnName("updated_by").HasColumnType("text");
        builder.Property(r => r.IsDeleted).HasColumnName("is_deleted").HasColumnType("boolean").HasDefaultValue(false).IsRequired();
        builder.Property(r => r.DeletedAt).HasColumnName("deleted_at").HasColumnType("timestamptz");
        builder.Property(r => r.DeletedBy).HasColumnName("deleted_by").HasColumnType("text");
        builder.Ignore(r => r.IsOpen);

        builder.HasIndex(r => new { r.EditionId, r.PageId })
               .HasDatabaseName("ix_edition_balloon_change_requests_edition_page");

        builder.HasOne<ChapterEdition>()
               .WithMany()
               .HasForeignKey(r => r.EditionId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Page>()
               .WithMany()
               .HasForeignKey(r => r.PageId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<User>()
               .WithMany()
               .HasForeignKey(r => r.RequestedByUserId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<User>()
               .WithMany()
               .HasForeignKey(r => r.ResolvedByUserId)
               .OnDelete(DeleteBehavior.SetNull);
    }
}
