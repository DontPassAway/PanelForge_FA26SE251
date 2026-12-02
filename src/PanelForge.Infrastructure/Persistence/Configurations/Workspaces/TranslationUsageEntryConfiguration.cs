using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Infrastructure.Persistence.Configurations.Workspaces;

internal sealed class TranslationUsageEntryConfiguration : IEntityTypeConfiguration<TranslationUsageEntry>
{
    public void Configure(EntityTypeBuilder<TranslationUsageEntry> b)
    {
        b.ToTable("translation_usage_ledger");
        b.HasKey(e => new { e.WorkspaceId, e.RequestId, e.Attempt });
        b.HasIndex(e => new { e.WorkspaceId, e.PeriodStartUtc, e.Meter });
        b.HasOne<StudioWorkspace>().WithMany().HasForeignKey(e => e.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        b.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
        b.Property(e => e.RequestId).HasColumnName("request_id");
        b.Property(e => e.Attempt).HasColumnName("attempt");
        b.Property(e => e.SeriesId).HasColumnName("series_id");
        b.Property(e => e.ChapterId).HasColumnName("chapter_id");
        b.Property(e => e.Provider).HasColumnName("provider");
        b.Property(e => e.Meter).HasColumnName("meter");
        b.Property(e => e.PeriodStartUtc).HasColumnName("period_start_utc");
        b.Property(e => e.ReservedAtUtc).HasColumnName("reserved_at_utc");
        b.Property(e => e.ExpiresAtUtc).HasColumnName("expires_at_utc");
        b.Property(e => e.ReservedUnits).HasColumnName("reserved_units");
        b.Property(e => e.ChargedUnits).HasColumnName("charged_units");
        b.Property(e => e.Characters).HasColumnName("characters");
        b.Property(e => e.Tokens).HasColumnName("tokens");
        b.Property(e => e.LatencyMs).HasColumnName("latency_ms");
        b.Property(e => e.CompletedAtUtc).HasColumnName("completed_at_utc");
        b.Property(e => e.Status).HasColumnName("status");
    }
}

internal sealed class SeriesTranslationConfigConfiguration : IEntityTypeConfiguration<SeriesTranslationConfig>
{
    public void Configure(EntityTypeBuilder<SeriesTranslationConfig> b)
    {
        b.ToTable("series_translation_configs");
        b.HasKey(c => c.SeriesId);
        b.HasOne<Series>().WithOne().HasForeignKey<SeriesTranslationConfig>(c => c.SeriesId);
        b.Property(c => c.SeriesId).HasColumnName("series_id").ValueGeneratedNever();
        b.Property(c => c.RowVersion).HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
        b.Property(c => c.Strategy).HasColumnName("strategy");
        b.Property(c => c.PrimaryProvider).HasColumnName("primary_provider");
        b.Property(c => c.FallbackProvider).HasColumnName("fallback_provider");
        b.Property(c => c.AutoFallback).HasColumnName("auto_fallback");
        b.Property(c => c.TimeoutSeconds).HasColumnName("timeout_seconds");
        b.Property(c => c.Retries).HasColumnName("retries");
        b.Property(c => c.UseBibleContext).HasColumnName("use_bible_context");
        b.Property(c => c.EnforceBalloonFit).HasColumnName("enforce_balloon_fit");
    }
}
