using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Bible;

namespace PanelForge.Infrastructure.Persistence.Configurations.Bible;

internal sealed class BibleGlossaryTermConfiguration : IEntityTypeConfiguration<BibleGlossaryTerm>
{
    public void Configure(EntityTypeBuilder<BibleGlossaryTerm> builder)
    {
        builder.ToTable("bible_glossary_terms");

        builder.HasKey(g => g.Id);
        builder.Property(g => g.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(g => g.BibleEntryId).HasColumnName("bible_entry_id").HasColumnType("uuid").IsRequired();
        builder.Property(g => g.LanguageCode).HasColumnName("language_code").HasColumnType("varchar(10)").IsRequired();
        builder.Property(g => g.Term).HasColumnName("term").HasColumnType($"varchar({BibleGlossaryTerm.MaxTermLength})").IsRequired();

        builder.Property(g => g.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(g => g.CreatedBy).HasColumnName("created_by").HasColumnType("varchar(100)");
        builder.Property(g => g.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Property(g => g.UpdatedBy).HasColumnName("updated_by").HasColumnType("varchar(100)");

        // Xoá vật lý (audit log giữ lịch sử): soft-delete sẽ chặn tạo lại thuật ngữ cùng mục + ngôn ngữ vì unique index
        builder.Ignore(g => g.IsDeleted);
        builder.Ignore(g => g.DeletedAt);
        builder.Ignore(g => g.DeletedBy);

        builder.HasIndex(g => new { g.BibleEntryId, g.LanguageCode }).IsUnique()
               .HasDatabaseName("ux_bible_glossary_terms_entry_language");

        builder.HasOne<BibleEntry>().WithMany().HasForeignKey(g => g.BibleEntryId).OnDelete(DeleteBehavior.Cascade);
    }
}
