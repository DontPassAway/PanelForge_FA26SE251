using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Payments;

namespace PanelForge.Infrastructure.Persistence.Configurations.Payments;

internal sealed class PaymentExceptionConfiguration : IEntityTypeConfiguration<PaymentException>
{
    public void Configure(EntityTypeBuilder<PaymentException> builder)
    {
        builder.ToTable("payment_exceptions");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();

        builder.Property(e => e.OrderCode).HasColumnName("order_code").HasColumnType("varchar(64)").IsRequired();
        builder.Property(e => e.UserId).HasColumnName("user_id").HasColumnType("uuid");
        builder.Property(e => e.AmountVnd).HasColumnName("amount_vnd").HasColumnType("numeric(15,2)").IsRequired();
        builder.Property(e => e.Reason)
               .HasColumnName("reason")
               .HasColumnType("varchar(30)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<PaymentExceptionReason>(v))
               .IsRequired();
        builder.Property(e => e.ProviderReference).HasColumnName("provider_reference").HasColumnType("varchar(128)").IsRequired();
        builder.Property(e => e.BankReferenceCode).HasColumnName("bank_reference_code").HasColumnType("varchar(64)");
        builder.Property(e => e.BankAccountNo).HasColumnName("bank_account_no").HasColumnType("varchar(50)");
        builder.Property(e => e.Details).HasColumnName("details").HasColumnType("text");
        builder.Property(e => e.Status)
               .HasColumnName("status")
               .HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<PaymentExceptionStatus>(v))
               .IsRequired();
        builder.Property(e => e.ResolvedAt).HasColumnName("resolved_at").HasColumnType("timestamptz");
        builder.Property(e => e.ResolvedByUserId).HasColumnName("resolved_by_user_id").HasColumnType("uuid");
        builder.Property(e => e.ResolutionNote).HasColumnName("resolution_note").HasColumnType("text");
        builder.Property(e => e.RefundOrderCode).HasColumnName("refund_order_code").HasColumnType("varchar(64)");

        builder.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(e => e.IsDeleted).HasColumnName("is_deleted").HasColumnType("boolean").HasDefaultValue(false).IsRequired();

        // Webhook SePay gửi lại cùng một giao dịch không được tạo hai ngoại lệ
        builder.HasIndex(e => e.ProviderReference).IsUnique().HasDatabaseName("ix_payment_exceptions_provider_reference");
        builder.HasIndex(e => new { e.Status, e.CreatedAt }).HasDatabaseName("ix_payment_exceptions_status_created_at");
    }
}
