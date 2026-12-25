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
            // Giá 0đ chỉ còn cho dòng gói Miễn phí cũ (OPS-43); StudioPlan chặn tạo mới từ Q67, nên không siết ràng buộc này.
            t.HasCheckConstraint("ck_studio_plans_price_valid", "price_vnd > 0 OR (price_vnd = 0 AND kind = 'OpenStudio')");
            t.HasCheckConstraint("ck_studio_plans_max_studios",
                "(kind = 'OpenStudio' AND max_studios BETWEEN 1 AND 100) OR (kind = 'TopUp' AND max_studios IS NULL)");
            t.HasCheckConstraint("ck_studio_plans_resources_non_negative", "storage_bytes >= 0 AND ai_tokens >= 0");
        });

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(p => p.Kind).HasColumnName("kind").HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<PanelForge.Domain.Enums.StudioPlanKind>(v))
               .IsRequired();
        builder.Property(p => p.Name).HasColumnName("name").HasColumnType("varchar(80)").IsRequired();
        builder.Property(p => p.Description).HasColumnName("description").HasColumnType("varchar(500)");
        builder.Property(p => p.PriceVnd).HasColumnName("price_vnd").HasColumnType("integer").IsRequired();
        builder.Property(p => p.StorageBytes).HasColumnName("storage_bytes").HasColumnType("bigint").IsRequired();
        builder.Property(p => p.AiTokens).HasColumnName("ai_tokens").HasColumnType("bigint").IsRequired();
        builder.Property(p => p.MaxStudios).HasColumnName("max_studios").HasColumnType("integer");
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
