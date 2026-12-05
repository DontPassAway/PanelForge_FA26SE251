using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Infrastructure.Persistence.Configurations.Workspaces;

internal sealed class WorkspaceAiConfigConfiguration : IEntityTypeConfiguration<WorkspaceAiConfig>
{
    public void Configure(EntityTypeBuilder<WorkspaceAiConfig> builder)
    {
        builder.ToTable("workspace_ai_configs");
        builder.Property(c => c.MonthlyTranslationCharacterQuota).HasColumnName("monthly_translation_character_quota");
        builder.Property(c => c.MonthlyTranslationTokenQuota).HasColumnName("monthly_translation_token_quota");
        builder.Property(c => c.RowVersion)
               .HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id)
               .HasColumnName("id")
               .HasColumnType("uuid")
               .ValueGeneratedNever();

        builder.Property(c => c.WorkspaceId)
               .HasColumnName("workspace_id")
               .HasColumnType("uuid")
               .IsRequired();
        builder.HasIndex(c => c.WorkspaceId)
               .IsUnique()
               .HasDatabaseName("ix_workspace_ai_configs_workspace_id");

        builder.Property(c => c.Provider)
               .HasColumnName("provider")
               .HasColumnType("varchar(100)")
               .IsRequired();

        builder.Property(c => c.ApiKeyEncrypted)
               .HasColumnName("api_key_encrypted")
               .HasColumnType("text");

        builder.Property(c => c.ProviderCredentialId)
               .HasColumnName("provider_credential_id")
               .HasColumnType("uuid");
        builder.HasOne<PanelForge.Domain.Entities.Ai.AiProviderCredential>()
               .WithMany()
               .HasForeignKey(c => c.ProviderCredentialId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.Property(c => c.ImageProviderCredentialId)
               .HasColumnName("image_provider_credential_id")
               .HasColumnType("uuid");
        builder.HasOne<PanelForge.Domain.Entities.Ai.AiProviderCredential>()
               .WithMany()
               .HasForeignKey(c => c.ImageProviderCredentialId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.Property(c => c.IsEnabled)
               .HasColumnName("is_enabled")
               .HasColumnType("boolean")
               .HasDefaultValue(true)
               .IsRequired();

        builder.Property(c => c.MonthlyTokenQuota)
               .HasColumnName("monthly_token_quota")
               .HasColumnType("bigint")
               .HasDefaultValue(1000000L)
               .IsRequired();

        builder.Property(c => c.UsedTokensCurrentMonth)
               .HasColumnName("used_tokens_current_month")
               .HasColumnType("bigint")
               .HasDefaultValue(0L)
               .IsRequired();

        builder.Property(c => c.MonthlyImageQuota)
               .HasColumnName("monthly_image_quota")
               .HasColumnType("bigint")
               .HasDefaultValue(0L)
               .IsRequired();

        builder.Property(c => c.UsedImagesCurrentMonth)
               .HasColumnName("used_images_current_month")
               .HasColumnType("bigint")
               .HasDefaultValue(0L)
               .IsRequired();

        // KE_HOACH_AI_SINH_ANH mục 13: quota ảnh theo ngày UTC, 0 = không giới hạn
        builder.Property(c => c.DailyImageQuota).HasColumnName("daily_image_quota").HasColumnType("bigint").HasDefaultValue(0L).IsRequired();
        builder.Property(c => c.UsedImagesToday).HasColumnName("used_images_today").HasColumnType("bigint").HasDefaultValue(0L).IsRequired();
        builder.Property(c => c.ImageDay).HasColumnName("image_day").HasColumnType("timestamptz");

        // OPS-24: 0 = không giới hạn; Studio có từ trước giữ không giới hạn cho tới khi Admin đặt
        builder.Property(c => c.MonthlyRequestQuota)
               .HasColumnName("monthly_request_quota")
               .HasColumnType("bigint")
               .HasDefaultValue(0L)
               .IsRequired();

        builder.Property(c => c.UsedRequestsCurrentMonth)
               .HasColumnName("used_requests_current_month")
               .HasColumnType("bigint")
               .HasDefaultValue(0L)
               .IsRequired();

        builder.Property(c => c.RequestsPerMinuteLimit)
               .HasColumnName("requests_per_minute_limit")
               .HasDefaultValue(0)
               .IsRequired();

        builder.Property(c => c.RateWindowStartedAt)
               .HasColumnName("rate_window_started_at")
               .HasColumnType("timestamptz");

        builder.Property(c => c.RequestsInRateWindow)
               .HasColumnName("requests_in_rate_window")
               .HasDefaultValue(0)
               .IsRequired();

        builder.Property(c => c.AllowedModelsJson)
               .HasColumnName("allowed_models_json")
               .HasColumnType("jsonb")
               .HasDefaultValueSql("'[]'::jsonb")
               .IsRequired();

        builder.Property(c => c.ImageBlockedTerms)
               .HasColumnName("image_blocked_terms")
               .HasColumnType("text[]")
               .HasDefaultValueSql("'{}'::text[]")
               .IsRequired();

        builder.Property(c => c.LastResetAt)
               .HasColumnName("last_reset_at")
               .HasColumnType("timestamptz");

        builder.Property(c => c.CreatedAt)
               .HasColumnName("created_at")
               .HasColumnType("timestamptz")
               .IsRequired();

        builder.Property(c => c.UpdatedAt)
               .HasColumnName("updated_at")
               .HasColumnType("timestamptz");

        builder.HasOne(c => c.Workspace)
               .WithOne()
               .HasForeignKey<WorkspaceAiConfig>(c => c.WorkspaceId)
               .OnDelete(DeleteBehavior.Cascade);
    }
}
