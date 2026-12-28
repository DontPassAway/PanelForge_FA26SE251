using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Infrastructure.Persistence.Configurations.Workspaces;

internal sealed class StudioHolidayConfiguration : IEntityTypeConfiguration<StudioHoliday>
{
    public void Configure(EntityTypeBuilder<StudioHoliday> builder)
    {
        builder.ToTable("studio_holidays");

        builder.HasKey(h => h.Id);
        builder.Property(h => h.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(h => h.WorkspaceId).HasColumnName("workspace_id").HasColumnType("uuid").IsRequired();
        builder.Property(h => h.Date).HasColumnName("date").HasColumnType("date").IsRequired();
        builder.Property(h => h.Name).HasColumnName("name").HasColumnType($"varchar({StudioHoliday.MaxNameLength})").IsRequired();

        builder.HasIndex(h => new { h.WorkspaceId, h.Date })
               .IsUnique()
               .HasDatabaseName("ux_studio_holidays_workspace_date");

        builder.HasOne<StudioWorkspace>()
               .WithMany()
               .HasForeignKey(h => h.WorkspaceId)
               .OnDelete(DeleteBehavior.Cascade);
    }
}
