using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Payments;

namespace PanelForge.Infrastructure.Persistence.Configurations.Payments;

internal sealed class SepayReconciliationDayConfiguration : IEntityTypeConfiguration<SepayReconciliationDay>
{
    public void Configure(EntityTypeBuilder<SepayReconciliationDay> builder)
    {
        builder.ToTable("sepay_reconciliation_days");

        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();

        builder.Property(d => d.Date).HasColumnName("date").HasColumnType("date").IsRequired();
        builder.Property(d => d.SystemTotalVnd).HasColumnName("system_total_vnd").HasColumnType("numeric(15,2)").IsRequired();
        builder.Property(d => d.SepayTotalVnd).HasColumnName("sepay_total_vnd").HasColumnType("numeric(15,2)").IsRequired();
        builder.Property(d => d.DifferenceVnd).HasColumnName("difference_vnd").HasColumnType("numeric(15,2)").IsRequired();
        builder.Property(d => d.Status)
               .HasColumnName("status")
               .HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<SepayReconciliationStatus>(v))
               .IsRequired();
        builder.Property(d => d.ErrorMessage).HasColumnName("error_message").HasColumnType("text");
        builder.Property(d => d.DiscrepanciesJson).HasColumnName("discrepancies_json").HasColumnType("jsonb").IsRequired();
        builder.Property(d => d.CheckedAtUtc).HasColumnName("checked_at_utc").HasColumnType("timestamptz").IsRequired();

        builder.Property(d => d.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(d => d.IsDeleted).HasColumnName("is_deleted").HasColumnType("boolean").HasDefaultValue(false).IsRequired();

        builder.HasIndex(d => d.Date).IsUnique().HasDatabaseName("ix_sepay_reconciliation_days_date");
    }
}
