using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

internal sealed class SeriesWorkSlotConfiguration : IEntityTypeConfiguration<SeriesWorkSlot>
{
    public void Configure(EntityTypeBuilder<SeriesWorkSlot> builder)
    {
        builder.ToTable("series_work_slots");

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(s => s.SeriesId).HasColumnName("series_id").HasColumnType("uuid").IsRequired();
        builder.Property(s => s.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(s => s.WorkType)
               .HasColumnName("work_type")
               .HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<WorkType>(v))
               .IsRequired();
        builder.Property(s => s.IsDefault).HasColumnName("is_default").IsRequired();
        builder.Property(s => s.StartedAt).HasColumnName("started_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(s => s.EndedAt).HasColumnName("ended_at").HasColumnType("timestamptz");
        builder.Property(s => s.AssignedById).HasColumnName("assigned_by_id").HasColumnType("uuid").IsRequired();
        builder.Ignore(s => s.IsActive);

        builder.HasIndex(s => new { s.SeriesId, s.UserId, s.WorkType })
               .IsUnique()
               .HasFilter("ended_at IS NULL")
               .HasDatabaseName("ix_series_work_slots_active");
        builder.HasIndex(s => new { s.SeriesId, s.UserId }).HasDatabaseName("ix_series_work_slots_series_user");
        builder.HasIndex(s => s.UserId).HasDatabaseName("ix_series_work_slots_user");

        builder.HasOne<Series>().WithMany().HasForeignKey(s => s.SeriesId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
