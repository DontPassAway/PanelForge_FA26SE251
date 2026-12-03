using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Infrastructure.Persistence.Configurations.Workspaces;

internal sealed class StudioPublisherGrantConfiguration : IEntityTypeConfiguration<StudioPublisherGrant>
{
    public void Configure(EntityTypeBuilder<StudioPublisherGrant> builder)
    {
        builder.ToTable("studio_publisher_grants");

        builder.HasKey(g => g.Id);
        builder.Property(g => g.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(g => g.WorkspaceId).HasColumnName("workspace_id").HasColumnType("uuid").IsRequired();
        builder.Property(g => g.PublisherUserId).HasColumnName("publisher_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(g => g.GrantedByUserId).HasColumnName("granted_by_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(g => g.GrantedAt).HasColumnName("granted_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(g => g.RevokedByUserId).HasColumnName("revoked_by_user_id").HasColumnType("uuid");
        builder.Property(g => g.RevokedAt).HasColumnName("revoked_at").HasColumnType("timestamptz");
        builder.Property(g => g.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(g => g.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Ignore(g => g.IsActive);

        // Mỗi (Studio, Publisher) chỉ một quyền đang hiệu lực; cấp trùng lúc → vi phạm unique → 409
        builder.HasIndex(g => new { g.WorkspaceId, g.PublisherUserId })
               .IsUnique()
               .HasFilter("revoked_at IS NULL AND is_deleted = false")
               .HasDatabaseName("ux_studio_publisher_grants_active");
        builder.HasIndex(g => g.PublisherUserId).HasDatabaseName("ix_studio_publisher_grants_publisher");

        builder.HasOne(g => g.Workspace).WithMany().HasForeignKey(g => g.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(g => g.PublisherUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(g => g.GrantedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(g => g.RevokedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
