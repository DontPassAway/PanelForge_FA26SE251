using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Workflow;

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("notifications");

        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id)
               .HasColumnName("id")
               .HasColumnType("uuid")
               .ValueGeneratedNever();

        builder.Property(n => n.UserId)
               .HasColumnName("user_id")
               .HasColumnType("uuid")
               .IsRequired();
        builder.HasIndex(n => new { n.UserId, n.ReadAt })
               .HasDatabaseName("ix_notifications_user_read");
        builder.HasIndex(n => new { n.UserId, n.CreatedAt })
               .IsDescending(false, true)
               .HasDatabaseName("ix_notifications_user_created");

        builder.Property(n => n.Type)
               .HasColumnName("type")
               .HasColumnType("varchar(40)")
               .HasConversion(
                   v => v.ToString(),
                   v => Enum.Parse<NotificationType>(v))
               .IsRequired();

        builder.Property(n => n.Title)
               .HasColumnName("title")
               .HasColumnType("varchar(200)")
               .IsRequired();

        builder.Property(n => n.Message)
               .HasColumnName("message")
               .HasColumnType("text")
               .IsRequired();

        builder.Property(n => n.AssignmentId)
               .HasColumnName("assignment_id")
               .HasColumnType("uuid");
        builder.HasIndex(n => n.AssignmentId)
               .HasDatabaseName("ix_notifications_assignment_id");

        builder.Property(n => n.ChapterId)
               .HasColumnName("chapter_id")
               .HasColumnType("uuid");

        builder.Property(n => n.SeriesId)
               .HasColumnName("series_id")
               .HasColumnType("uuid");

        builder.Property(n => n.BibleEntryId)
               .HasColumnName("bible_entry_id")
               .HasColumnType("uuid");

        builder.Property(n => n.Language)
               .HasColumnName("language")
               .HasColumnType("varchar(8)");

        builder.Property(n => n.OrderCode)
               .HasColumnName("order_code")
               .HasColumnType("varchar(64)");

        builder.Property(n => n.AmountVnd)
               .HasColumnName("amount_vnd")
               .HasColumnType("numeric(18,2)");

        // Hàng đợi push: thông báo chưa xử lý push (TASK-43).
        builder.Property(n => n.PushHandledAt)
               .HasColumnName("push_handled_at")
               .HasColumnType("timestamptz");
        builder.HasIndex(n => n.CreatedAt)
               .HasFilter("push_handled_at IS NULL")
               .HasDatabaseName("ix_notifications_push_pending");
        // Chống gửi trùng Tập mới: tra theo người nhận + chương.
        builder.HasIndex(n => new { n.UserId, n.ChapterId, n.Type })
               .HasDatabaseName("ix_notifications_user_chapter_type");

        builder.Property(n => n.ReadAt)
               .HasColumnName("read_at")
               .HasColumnType("timestamptz");

        builder.Property(n => n.CreatedAt)
               .HasColumnName("created_at")
               .HasColumnType("timestamptz")
               .IsRequired();

        builder.Property(n => n.UpdatedAt)
               .HasColumnName("updated_at")
               .HasColumnType("timestamptz");

        builder.HasOne<User>()
               .WithMany()
               .HasForeignKey(n => n.UserId)
               .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ReaderNotificationPreferenceConfiguration : IEntityTypeConfiguration<ReaderNotificationPreference>
{
    public void Configure(EntityTypeBuilder<ReaderNotificationPreference> builder)
    {
        builder.ToTable("reader_notification_preferences");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(p => p.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.HasIndex(p => p.UserId).IsUnique().HasDatabaseName("ix_reader_notification_preferences_user");
        builder.Property(p => p.NewEpisodes).HasColumnName("new_episodes").HasColumnType("boolean").IsRequired();
        builder.Property(p => p.WalletTransactions).HasColumnName("wallet_transactions").HasColumnType("boolean").IsRequired();
        builder.Property(p => p.System).HasColumnName("system").HasColumnType("boolean").IsRequired();
        builder.Property(p => p.QuietStartMinute).HasColumnName("quiet_start_minute").HasColumnType("int");
        builder.Property(p => p.QuietEndMinute).HasColumnName("quiet_end_minute").HasColumnType("int");
        builder.Property(p => p.TimeZone).HasColumnName("time_zone").HasColumnType("varchar(64)").IsRequired();
        builder.Property(p => p.MutedSeriesIds).HasColumnName("muted_series_ids").HasColumnType("uuid[]").IsRequired();
        builder.Property(p => p.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(p => p.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PushDeviceConfiguration : IEntityTypeConfiguration<PushDevice>
{
    public void Configure(EntityTypeBuilder<PushDevice> builder)
    {
        builder.ToTable("push_devices");
        // Xóa thật (token là dữ liệu thiết bị, và khóa duy nhất trên token không được vướng bản ghi đã xóa mềm).
        builder.Ignore(d => d.IsDeleted);
        builder.Ignore(d => d.DeletedAt);
        builder.Ignore(d => d.DeletedBy);
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(d => d.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.HasIndex(d => d.UserId).HasDatabaseName("ix_push_devices_user");
        builder.Property(d => d.Token).HasColumnName("token").HasColumnType($"varchar({PushDevice.MaxTokenLength})").IsRequired();
        builder.HasIndex(d => d.Token).IsUnique().HasDatabaseName("ix_push_devices_token");
        builder.Property(d => d.Platform).HasColumnName("platform").HasColumnType("varchar(16)").IsRequired();
        builder.Property(d => d.LastSeenAt).HasColumnName("last_seen_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(d => d.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(d => d.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
