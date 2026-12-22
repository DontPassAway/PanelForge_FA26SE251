using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;

namespace PanelForge.Infrastructure.Persistence.Configurations.Story;

internal sealed class StoryFactConfiguration : IEntityTypeConfiguration<StoryFact>
{
    public void Configure(EntityTypeBuilder<StoryFact> b)
    {
        b.ToTable("story_facts");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.SeriesId).HasColumnName("series_id");
        b.Property(x => x.SubjectEntryId).HasColumnName("subject_entry_id");
        b.Property(x => x.Predicate).HasColumnName("predicate").HasMaxLength(12);
        b.Property(x => x.ObjectEntryId).HasColumnName("object_entry_id");
        b.Property(x => x.Value).HasColumnName("value").HasMaxLength(200);
        b.Property(x => x.FromChapter).HasColumnName("from_chapter").HasPrecision(5, 1);
        b.Property(x => x.ToChapter).HasColumnName("to_chapter").HasPrecision(5, 1);
        b.Property(x => x.Source).HasColumnName("source").HasMaxLength(10);
        b.Property(x => x.CreatedBy).HasColumnName("created_by");
        b.Property(x => x.UpdatedBy).HasColumnName("updated_by");
        b.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        b.Property(x => x.RowVersion).HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
        b.HasOne<Series>().WithMany().HasForeignKey(x => x.SeriesId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<BibleEntry>().WithMany().HasForeignKey(x => x.SubjectEntryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<BibleEntry>().WithMany().HasForeignKey(x => x.ObjectEntryId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.SubjectEntryId, x.Predicate, x.ObjectEntryId, x.Value, x.FromChapter })
            .IsUnique().AreNullsDistinct(false).HasFilter("source = 'Migrated'");
    }
}
