using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

internal sealed class SfxEntryConfiguration : IEntityTypeConfiguration<SfxEntry>
{
    public void Configure(EntityTypeBuilder<SfxEntry> builder)
    {
        builder.ToTable("sfx_entries");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(e => e.Key).HasColumnName("key").HasColumnType($"varchar({SfxEntry.MaxKeyLength})").IsRequired();
        builder.HasIndex(e => e.Key).IsUnique().HasDatabaseName("ix_sfx_entries_key");
        builder.Property(e => e.Category).HasColumnName("category").HasColumnType("varchar(20)")
               .HasConversion<string>().IsRequired();
        builder.Property(e => e.Intensity).HasColumnName("intensity").HasColumnType("int").IsRequired();
        builder.Property(e => e.UsageNote).HasColumnName("usage_note")
               .HasColumnType($"varchar({SfxEntry.MaxUsageNoteLength})");
        builder.Property(e => e.IsArchived).HasColumnName("is_archived").HasDefaultValue(false).IsRequired();
        builder.Property(e => e.Version).HasColumnName("version").HasColumnType("int")
               .HasDefaultValue(0).IsConcurrencyToken().IsRequired();
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");

        builder.HasMany(e => e.Variants).WithOne().HasForeignKey(v => v.SfxEntryId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(e => e.Variants).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class SfxVariantConfiguration : IEntityTypeConfiguration<SfxVariant>
{
    public void Configure(EntityTypeBuilder<SfxVariant> builder)
    {
        builder.ToTable("sfx_variants");

        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(v => v.SfxEntryId).HasColumnName("sfx_entry_id").HasColumnType("uuid").IsRequired();
        builder.Property(v => v.Language).HasColumnName("language").HasColumnType("varchar(8)").IsRequired();
        builder.Property(v => v.Text).HasColumnName("text").HasColumnType($"varchar({SfxVariant.MaxTextLength})").IsRequired();
        builder.Property(v => v.Reading).HasColumnName("reading").HasColumnType($"varchar({SfxVariant.MaxReadingLength})");
        builder.Property(v => v.Meaning).HasColumnName("meaning").HasColumnType($"varchar({SfxVariant.MaxMeaningLength})");
        builder.Property(v => v.IsPrimary).HasColumnName("is_primary").IsRequired();
        builder.Property(v => v.FontFamily).HasColumnName("font_family").HasColumnType("varchar(80)").IsRequired();
        builder.Property(v => v.SizeLevel).HasColumnName("size_level").HasColumnType("varchar(4)")
               .HasConversion<string>().IsRequired();

        builder.HasIndex(v => new { v.SfxEntryId, v.Language }, "ix_sfx_variants_entry_language");
        // Mỗi ngôn ngữ của một mục chỉ có một cách viết chính
        builder.HasIndex(v => new { v.SfxEntryId, v.Language }, "ux_sfx_variants_entry_language_primary")
               .IsUnique().HasFilter("is_primary = true");
    }
}
