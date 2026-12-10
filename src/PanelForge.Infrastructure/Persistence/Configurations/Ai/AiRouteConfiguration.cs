using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Ai;

namespace PanelForge.Infrastructure.Persistence.Configurations.Ai;

internal sealed class AiRouteConfiguration : IEntityTypeConfiguration<AiRoute>
{
    public void Configure(EntityTypeBuilder<AiRoute> builder)
    {
        builder.ToTable("ai_routes");
        builder.HasKey(r => r.Capability);
        builder.Property(r => r.Capability).HasColumnName("capability").HasColumnType("varchar(20)")
               .HasConversion<string>().ValueGeneratedNever();
        builder.Property(r => r.PrimaryCredentialId).HasColumnName("primary_credential_id").IsRequired();
        builder.Property(r => r.FallbackCredentialId).HasColumnName("fallback_credential_id");
        builder.Property(r => r.IsEnabled).HasColumnName("is_enabled").HasDefaultValue(true).IsRequired();
        builder.Property(r => r.ChangedByUserId).HasColumnName("changed_by_user_id");
        builder.Property(r => r.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(r => r.RowVersion).HasColumnName("xmin").HasColumnType("xid").IsRowVersion();

        builder.HasOne<AiProviderCredential>().WithMany().HasForeignKey(r => r.PrimaryCredentialId)
               .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AiProviderCredential>().WithMany().HasForeignKey(r => r.FallbackCredentialId)
               .OnDelete(DeleteBehavior.Restrict);
    }
}
