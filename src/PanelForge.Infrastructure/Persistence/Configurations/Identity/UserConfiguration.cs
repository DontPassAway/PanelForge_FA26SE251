using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Identity;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users");

        builder.HasKey(u => u.Id);
        builder.Property(u => u.Id)
               .HasColumnName("id")
               .HasColumnType("uuid")
               .ValueGeneratedNever();

        builder.Property(u => u.FirebaseUid)
               .HasColumnName("firebase_uid")
               .HasColumnType("varchar(128)");
        builder.HasIndex(u => u.FirebaseUid)
               .IsUnique()
               .HasDatabaseName("ix_users_firebase_uid");

        builder.Property(u => u.Email)
               .HasColumnName("email")
               .HasColumnType("varchar(320)")
               .IsRequired();
        builder.HasIndex(u => u.Email)
               .IsUnique()
               .HasDatabaseName("ix_users_email");

        builder.Property(u => u.PasswordHash)
               .HasColumnName("password_hash")
               .HasColumnType("varchar(255)");

        builder.Property(u => u.LastPasswordChangedAt)
               .HasColumnName("last_password_changed_at")
               .HasColumnType("timestamptz");

        builder.Property(u => u.FullName)
               .HasColumnName("full_name")
               .HasColumnType("varchar(255)")
               .IsRequired();

        builder.Property(u => u.PhoneNumber)
               .HasColumnName("phone_number")
               .HasColumnType("varchar(20)");

        builder.Property(u => u.AvatarUrl)
               .HasColumnName("avatar_url")
               .HasColumnType("varchar(2048)");

        builder.Property(u => u.ProfileCoverPresetId)
               .HasColumnName("profile_cover_preset_id")
               .HasColumnType("varchar(64)");

        builder.Property(u => u.PreferredReadingLanguage)
               .HasColumnName("preferred_reading_language")
               .HasColumnType("varchar(10)");

        builder.Property(u => u.CreatedAt)
               .HasColumnName("created_at")
               .HasColumnType("timestamptz")
               .IsRequired();

        builder.Property(u => u.IsActive)
               .HasColumnName("is_active")
               .HasDefaultValue(true)
               .IsRequired();

        builder.Property(u => u.Role)
               .HasColumnName("role")
               .HasColumnType("varchar(30)")
               .HasConversion(
                   v => v.ToString(),
                   v => Enum.Parse<SystemRole>(v))
               .HasDefaultValue(SystemRole.User)
               .IsRequired();

        // Q12: toàn nền tảng chỉ có đúng một tài khoản Publisher đang hoạt động
        builder.HasIndex(u => u.Role)
               .IsUnique()
               .HasFilter("role = 'Publisher' AND is_active = true")
               .HasDatabaseName("ux_users_single_active_publisher");

        builder.Property(u => u.IsEmailConfirmed)
               .HasColumnName("is_email_confirmed")
               .HasDefaultValue(false)
               .IsRequired();

        builder.Property(u => u.EmailVerificationToken)
               .HasColumnName("email_verification_token")
               .HasColumnType("varchar(255)");
        builder.HasIndex(u => u.EmailVerificationToken)
               .HasDatabaseName("ix_users_email_verification_token");

        builder.Property(u => u.EmailVerificationTokenExpiresAt)
               .HasColumnName("email_verification_token_expires_at")
               .HasColumnType("timestamptz");

        builder.Property(u => u.PasswordResetToken)
               .HasColumnName("password_reset_token")
               .HasColumnType("varchar(255)");
        builder.HasIndex(u => u.PasswordResetToken)
               .HasDatabaseName("ix_users_password_reset_token");

        builder.Property(u => u.PasswordResetTokenExpiresAt)
               .HasColumnName("password_reset_token_expires_at")
               .HasColumnType("timestamptz");

        builder.Property(u => u.OtpFailedAttempts)
               .HasColumnName("otp_failed_attempts")
               .HasDefaultValue(0)
               .IsRequired();

        builder.Property(u => u.TwoFactorEnabled)
               .HasColumnName("two_factor_enabled")
               .HasDefaultValue(false)
               .IsRequired();

        builder.Property(u => u.TwoFactorSecret)
               .HasColumnName("two_factor_secret")
               .HasColumnType("varchar(255)");

        builder.Property(u => u.TwoFactorLastUsedStep)
               .HasColumnName("two_factor_last_used_step");

        // 10 hash hex 64 ký tự + dấu ';' (~650 ký tự)
        builder.Property(u => u.TwoFactorRecoveryCodes)
               .HasColumnName("two_factor_recovery_codes")
               .HasColumnType("varchar(1000)");

        builder.Ignore(u => u.TwoFactorRecoveryCodesLeft);

        // BR-22: Studio creation permission flag (Admin-granted)
        builder.Property(u => u.CanCreateStudio)
               .HasColumnName("can_create_studio")
               .HasDefaultValue(false)
               .IsRequired();

        builder.HasMany(u => u.OwnedWorkspaces)
               .WithOne(w => w.Owner)
               .HasForeignKey(w => w.OwnerId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(u => u.WorkspaceMemberships)
               .WithOne(m => m.User)
               .HasForeignKey(m => m.UserId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.AssignedTasks)
               .WithOne(a => a.Assignee)
               .HasForeignKey(a => a.AssigneeUserId)
               .OnDelete(DeleteBehavior.Restrict);

        // Bỏ qua các thuộc tính Soft-delete và Audit của BaseEntity do bảng users trong PostgreSQL không có các cột này
        builder.Ignore(u => u.IsDeleted);
        builder.Ignore(u => u.DeletedAt);
        builder.Ignore(u => u.DeletedBy);
        builder.Ignore(u => u.CreatedBy);
        builder.Ignore(u => u.UpdatedAt);
        builder.Ignore(u => u.UpdatedBy);
    }
}
