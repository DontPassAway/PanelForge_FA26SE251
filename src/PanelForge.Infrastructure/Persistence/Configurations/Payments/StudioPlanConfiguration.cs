using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Payments;

namespace PanelForge.Infrastructure.Persistence.Configurations.Payments;

internal sealed class StudioPlanConfiguration : IEntityTypeConfiguration<StudioPlan>
{
    public void Configure(EntityTypeBuilder<StudioPlan> builder)
    {
        builder.ToTable("studio_plans", t =>
        {
            t.HasCheckConstraint("ck_studio_plans_price_positive", "price_vnd > 0");
            t.HasCheckConstraint("ck_studio_plans_resources_non_negative", "storage_bytes >= 0 AND ai_tokens >= 0");
        });

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(p => p.Name).HasColumnName("name").HasColumnType("varchar(80)").IsRequired();
        builder.Property(p => p.Description).HasColumnName("description").HasColumnType("varchar(500)");
        builder.Property(p => p.PriceVnd).HasColumnName("price_vnd").HasColumnType("integer").IsRequired();
        builder.Property(p => p.StorageBytes).HasColumnName("storage_bytes").HasColumnType("bigint").IsRequired();
        builder.Property(p => p.AiTokens).HasColumnName("ai_tokens").HasColumnType("bigint").IsRequired();
        builder.Property(p => p.IsHighlighted).HasColumnName("is_highlighted").HasColumnType("boolean").IsRequired();
        builder.Property(p => p.SortOrder).HasColumnName("sort_order").HasColumnType("integer").IsRequired();
        builder.Property(p => p.IsActive).HasColumnName("is_active").HasColumnType("boolean").IsRequired();
        builder.Property(p => p.ChangedByUserId).HasColumnName("changed_by_user_id").HasColumnType("uuid").IsRequired();

        builder.Property(p => p.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(p => p.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Property(p => p.IsDeleted).HasColumnName("is_deleted").HasColumnType("boolean").HasDefaultValue(false).IsRequired();

        builder.HasIndex(p => new { p.IsActive, p.SortOrder }).HasDatabaseName("ix_studio_plans_active_sort");

        builder.HasOne<PanelForge.Domain.Entities.Identity.User>()
               .WithMany()
               .HasForeignKey(p => p.ChangedByUserId)
               .OnDelete(DeleteBehavior.Restrict);
    }
}
