using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Ai;

namespace PanelForge.Infrastructure.Persistence.Configurations.Ai;

internal sealed class AiProviderCredentialConfiguration : IEntityTypeConfiguration<AiProviderCredential>
{
    public void Configure(EntityTypeBuilder<AiProviderCredential> builder)
    {
        builder.ToTable("ai_provider_credentials");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(c => c.Name).HasColumnName("name").HasColumnType("varchar(100)").IsRequired();
        builder.Property(c => c.ProviderType).HasColumnName("provider_type").HasColumnType("varchar(50)").IsRequired();
        builder.Property(c => c.AccountId).HasColumnName("account_id").HasColumnType("varchar(100)");
        builder.Property(c => c.ApiKeyEncrypted).HasColumnName("api_key_encrypted").HasColumnType("text").IsRequired();
        builder.Property(c => c.TextModel).HasColumnName("text_model").HasColumnType("varchar(200)").IsRequired();
        builder.Property(c => c.ImageModel).HasColumnName("image_model").HasColumnType("varchar(200)");
        builder.Property(c => c.ImageFallbackModel).HasColumnName("image_fallback_model").HasColumnType("varchar(200)");
        builder.Property(c => c.IsEnabled).HasColumnName("is_enabled").HasDefaultValue(true).IsRequired();
        builder.Property(c => c.IsDefaultText).HasColumnName("is_default_text").HasDefaultValue(false).IsRequired();
        builder.Property(c => c.IsDefaultImage).HasColumnName("is_default_image").HasDefaultValue(false).IsRequired();
        builder.Property(c => c.DataUse).HasColumnName("data_use").HasConversion<string>().HasColumnType("varchar(20)")
               .HasDefaultValue(PanelForge.Domain.Enums.AiKeyDataUse.Unknown).IsRequired();
        builder.Property(c => c.LogRetentionDays).HasColumnName("log_retention_days");
        // Tối đa một API mặc định cho chữ và một cho ảnh (trong các bản ghi chưa xoá)
        builder.HasIndex(c => c.IsDefaultText).IsUnique().HasFilter("is_default_text AND NOT is_deleted")
            .HasDatabaseName("ux_ai_provider_credentials_default_text");
        builder.HasIndex(c => c.IsDefaultImage).IsUnique().HasFilter("is_default_image AND NOT is_deleted")
            .HasDatabaseName("ux_ai_provider_credentials_default_image");
    }
}
