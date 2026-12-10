using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Infrastructure.Persistence.Configurations.Workspaces;

internal sealed class StorageUsageSnapshotConfiguration : IEntityTypeConfiguration<StorageUsageSnapshot>
{
    public void Configure(EntityTypeBuilder<StorageUsageSnapshot> builder)
    {
        builder.ToTable("storage_usage_snapshots");

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();

        builder.Property(s => s.MeasuredAtUtc).HasColumnName("measured_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(s => s.TotalBytes).HasColumnName("total_bytes").HasColumnType("bigint").IsRequired();
        builder.Property(s => s.ObjectCount).HasColumnName("object_count").HasColumnType("integer").IsRequired();
        builder.Property(s => s.OrphanBytes).HasColumnName("orphan_bytes").HasColumnType("bigint").IsRequired();
        builder.Property(s => s.UnattributedBytes).HasColumnName("unattributed_bytes").HasColumnType("bigint").IsRequired();
        builder.Property(s => s.WorkspaceBreakdownJson).HasColumnName("workspace_breakdown_json").HasColumnType("jsonb").IsRequired();
        builder.Property(s => s.LastError).HasColumnName("last_error").HasColumnType("text");

        builder.Property(s => s.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(s => s.IsDeleted).HasColumnName("is_deleted").HasColumnType("boolean").HasDefaultValue(false).IsRequired();

        builder.HasIndex(s => s.MeasuredAtUtc).HasDatabaseName("ix_storage_usage_snapshots_measured_at_utc");
    }
}
