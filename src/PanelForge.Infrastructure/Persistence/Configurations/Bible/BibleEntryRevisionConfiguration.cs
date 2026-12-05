using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Bible;

namespace PanelForge.Infrastructure.Persistence.Configurations.Bible;

internal sealed class BibleEntryRevisionConfiguration : IEntityTypeConfiguration<BibleEntryRevision>
{
    public void Configure(EntityTypeBuilder<BibleEntryRevision> builder)
    {
        builder.ToTable("bible_entry_revisions");
        builder.Property(x => x.RowVersion)
               .HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id)
               .HasColumnName("id")
               .HasColumnType("uuid")
               .ValueGeneratedNever();

        builder.Property(r => r.BibleEntryId)
               .HasColumnName("bible_entry_id")
               .HasColumnType("uuid")
               .IsRequired();
        builder.HasIndex(r => r.BibleEntryId)
               .HasDatabaseName("ix_bible_entry_revisions_bible_entry_id");

        builder.Property(r => r.VersionNumber)
               .HasColumnName("version_number")
               .HasColumnType("integer")
               .IsRequired();
        // BIB-01: Ràng buộc duy nhất theo từng biến thể (bible_entry_id, stage_name, version_number)
        builder.HasIndex(r => new { r.BibleEntryId, r.StageName, r.VersionNumber })
               .IsUnique()
               .HasFilter("is_deleted = false")
               .HasDatabaseName("ix_bible_entry_revisions_bible_entry_id_stage_version");

        builder.Property(r => r.Summary)
               .HasColumnName("summary")
               .HasColumnType("varchar(500)")
               .IsRequired();

        builder.Property(r => r.SnapshotJson)
               .HasColumnName("snapshot_json")
               .HasColumnType("text")
               .IsRequired();

        builder.Property(r => r.AuthorId)
               .HasColumnName("author_id")
               .HasColumnType("uuid");

        builder.Property(r => r.ContentHash)
               .HasColumnName("content_hash")
               .HasColumnType("varchar(128)")
               .IsRequired();
        builder.HasIndex(r => r.ContentHash)
               .HasDatabaseName("ix_bible_entry_revisions_content_hash");

        builder.Property(r => r.AssociatedChapterId)
               .HasColumnName("associated_chapter_id")
               .HasColumnType("uuid");

        builder.Property(r => r.StageName)
               .HasColumnName("stage_name")
               .HasColumnType("varchar(100)")
               .HasDefaultValue("Mặc định")
               .IsRequired();

        builder.Property(r => r.IsInitialVersion)
               .HasColumnName("is_initial_version")
               .HasColumnType("boolean")
               .HasDefaultValue(false)
               .IsRequired();

        builder.Property(r => r.ArtistUserId)
               .HasColumnName("artist_user_id")
               .HasColumnType("uuid");

        builder.Property(r => r.AssignedArtistUserId)
               .HasColumnName("assigned_artist_user_id")
               .HasColumnType("uuid");

        builder.Property(r => r.AssignedById)
               .HasColumnName("assigned_by_id")
               .HasColumnType("uuid");

        builder.Property(r => r.AssignedAt)
               .HasColumnName("assigned_at")
               .HasColumnType("timestamptz");

        builder.Property(r => r.AssignmentDueDate)
               .HasColumnName("assignment_due_date")
               .HasColumnType("date");

        builder.Property(r => r.ReviewStatus)
               .HasColumnName("review_status")
               .HasColumnType("varchar(30)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<PanelForge.Domain.Enums.BibleRevisionStatus>(v))
               .HasDefaultValue(PanelForge.Domain.Enums.BibleRevisionStatus.Draft)
               .IsRequired();

        builder.Property(r => r.ConceptImageUrl)
               .HasColumnName("concept_image_url")
               .HasColumnType("text");

        builder.Property(r => r.CurrentConceptEventId)
               .HasColumnName("current_concept_event_id")
               .HasColumnType("uuid");

        builder.Property(r => r.WriterEndorsedByUserId)
               .HasColumnName("writer_endorsed_by_user_id")
               .HasColumnType("uuid");

        builder.Property(r => r.WriterEndorsedAt)
               .HasColumnName("writer_endorsed_at")
               .HasColumnType("timestamptz");

        builder.Property(r => r.WriterEndorsedConceptVersion)
               .HasColumnName("writer_endorsed_concept_version")
               .HasColumnType("integer");

        builder.HasOne(r => r.CurrentConceptEvent)
               .WithMany()
               .HasForeignKey(r => r.CurrentConceptEventId)
               .OnDelete(DeleteBehavior.SetNull);

        builder.Property(r => r.ReworkFeedback)
               .HasColumnName("rework_feedback")
               .HasColumnType("varchar(1000)");

        builder.Property(r => r.ReworkRound)
               .HasColumnName("rework_round")
               .HasColumnType("integer")
               .HasDefaultValue(0)
               .IsRequired();

        builder.Property(r => r.LockedAt)
               .HasColumnName("locked_at")
               .HasColumnType("timestamptz");

        builder.Property(r => r.LockedById)
               .HasColumnName("locked_by_id")
               .HasColumnType("uuid");

        builder.Property(r => r.SupersedesRevisionId)
               .HasColumnName("supersedes_revision_id")
               .HasColumnType("uuid");
        builder.HasIndex(r => r.SupersedesRevisionId)
               .HasDatabaseName("ix_bible_entry_revisions_supersedes_revision_id");

        builder.Property(r => r.CreatedAt)
               .HasColumnName("created_at")
               .HasColumnType("timestamptz")
               .IsRequired();

        builder.HasOne(r => r.SupersedesRevision)
               .WithMany()
               .HasForeignKey(r => r.SupersedesRevisionId)
               .OnDelete(DeleteBehavior.Restrict);
    }
}
