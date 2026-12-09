using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Platform;

namespace PanelForge.Infrastructure.Persistence.Configurations.Platform;

internal sealed class TranslationProviderFlagConfiguration : IEntityTypeConfiguration<TranslationProviderFlag>
{
    public void Configure(EntityTypeBuilder<TranslationProviderFlag> builder)
    {
        builder.ToTable("translation_provider_flags");
        builder.HasKey(x => x.Provider);
        builder.Property(x => x.Provider).ValueGeneratedNever();
    }
}
