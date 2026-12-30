using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Ai;

internal sealed class AiImageDraftConfiguration : IEntityTypeConfiguration<AiImageDraft>
{
    public void Configure(EntityTypeBuilder<AiImageDraft> builder)
    {
        builder.ToTable("ai_image_drafts", t =>
        {
            t.HasCheckConstraint("ck_ai_image_drafts_target",
                "(chapter_id IS NOT NULL AND page_id IS NOT NULL AND bible_entry_id IS NULL) OR "
                + "(chapter_id IS NULL AND page_id IS NULL AND panel_id IS NULL AND bible_entry_id IS NOT NULL)");
            t.HasCheckConstraint("ck_ai_image_drafts_kind",
                "((kind = 0 AND panel_id IS NOT NULL) OR (kind = 3 AND bible_entry_id IS NOT NULL) OR "
                + "(kind IN (1, 2) AND panel_id IS NULL AND bible_entry_id IS NULL)) AND "
                + "((kind = 2 AND base_reference_id IS NOT NULL AND patch_panel_id IS NOT NULL) OR "
                + "(kind <> 2 AND base_reference_id IS NULL AND patch_panel_id IS NULL))");
        });
        builder.Property(d => d.Kind).HasColumnName("kind").HasConversion<int>().HasDefaultValue(AiImageDraftKind.Panel);
        builder.Property(d => d.GeometrySnapshotJson).HasColumnName("geometry_snapshot").HasColumnType("jsonb");
        builder.Property(d => d.LayoutHash).HasColumnName("layout_hash").HasColumnType("varchar(64)");
        builder.Property(d => d.CanvasTransformJson).HasColumnName("canvas_transform").HasColumnType("jsonb");
        builder.Property(d => d.CheckResultJson).HasColumnName("check_result").HasColumnType("jsonb");
        builder.Ignore(d => d.CheckResult);
        builder.Property(d => d.SelfCheckStatus).HasColumnName("self_check_status").HasColumnType("varchar(20)").HasConversion<string>();
        builder.Property(d => d.IsAutoFix).HasColumnName("is_auto_fix").HasDefaultValue(false);
        builder.HasIndex(d => d.SelfCheckStatus).HasDatabaseName("ix_ai_image_drafts_self_check_open")
            .HasFilter("self_check_status IN ('Pending', 'Checking')");
        builder.Property(d => d.InputSourceReferenceIdsJson).HasColumnName("input_source_reference_ids")
            .HasColumnType("jsonb").HasDefaultValue("[]");
        builder.Property(d => d.BaseReferenceId).HasColumnName("base_reference_id");
        builder.Property(d => d.PatchPanelId).HasColumnName("patch_panel_id");
        builder.HasOne<AssetReference>().WithMany().HasForeignKey(d => d.BaseReferenceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Panel>().WithMany().HasForeignKey(d => d.PatchPanelId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(d => d.ReservedTokens).HasColumnName("reserved_tokens").HasDefaultValue(0L);
        builder.Property(d => d.ReservationSettled).HasColumnName("reservation_settled").HasDefaultValue(true);
        builder.Property(d => d.CountsTowardTryLimit).HasColumnName("counts_toward_try_limit").HasDefaultValue(false);
        builder.HasIndex(d => new { d.PageId, d.PipelineStageId, d.Kind }).HasDatabaseName("ix_ai_image_drafts_page_stage_kind");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();

        builder.Property(d => d.WorkspaceId).HasColumnName("workspace_id").HasColumnType("uuid").IsRequired();
        builder.Property(d => d.SeriesId).HasColumnName("series_id").HasColumnType("uuid").IsRequired();
        builder.Property(d => d.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid");
        builder.Property(d => d.PageId).HasColumnName("page_id").HasColumnType("uuid");
        builder.Property(d => d.PanelId).HasColumnName("panel_id").HasColumnType("uuid");
        builder.Property(d => d.BibleEntryId).HasColumnName("bible_entry_id").HasColumnType("uuid");
        builder.Property(d => d.PipelineStageId).HasColumnName("pipeline_stage_id").HasColumnType("uuid");
        builder.Property(d => d.Tool).HasColumnName("tool").HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<AiImageTool>(v)).IsRequired();
        builder.Property(d => d.Purpose).HasColumnName("purpose").HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<AiImageDraftPurpose>(v)).IsRequired();
        builder.Property(d => d.BackgroundOnly).HasColumnName("background_only").HasColumnType("boolean").IsRequired();
        builder.Property(d => d.Status).HasColumnName("status").HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<AiImageDraftStatus>(v)).IsRequired();
        builder.Property(d => d.RequestedByUserId).HasColumnName("requested_by_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(d => d.Instruction).HasColumnName("instruction").HasColumnType("varchar(2000)");
        builder.Property(d => d.Prompt).HasColumnName("prompt").HasColumnType("text").IsRequired();
        builder.Property(d => d.PromptTemplate).HasColumnName("prompt_template").HasColumnType("varchar(50)").IsRequired();
        builder.Property(d => d.BibleRevisionIdsJson).HasColumnName("bible_revision_ids_json").HasColumnType("text").IsRequired();
        builder.Property(d => d.ReferenceEntryIdsJson).HasColumnName("reference_entry_ids_json").HasColumnType("text").IsRequired();
        builder.Property(d => d.InputAssetReferenceId).HasColumnName("input_asset_reference_id").HasColumnType("uuid");
        builder.Property(d => d.PreviousPanelAssetReferenceId).HasColumnName("previous_panel_asset_reference_id").HasColumnType("uuid");
        builder.Property(d => d.ContentFingerprint).HasColumnName("content_fingerprint").HasColumnType("varchar(64)");
        builder.Property(d => d.Seed).HasColumnName("seed");
        builder.Property(d => d.ParentDraftId).HasColumnName("parent_draft_id").HasColumnType("uuid");
        builder.Property(d => d.Provider).HasColumnName("provider").HasColumnType("varchar(30)").IsRequired();
        builder.Property(d => d.Model).HasColumnName("model").HasColumnType("varchar(100)").IsRequired();
        builder.Property(d => d.RunId).HasColumnName("run_id").HasColumnType("uuid");
        builder.Property(d => d.AssetId).HasColumnName("asset_id").HasColumnType("uuid");
        builder.Property(d => d.Sha256).HasColumnName("sha256").HasColumnType("varchar(64)");
        builder.Property(d => d.ErrorCode).HasColumnName("error_code").HasColumnType("varchar(50)");
        builder.Property(d => d.ErrorMessage).HasColumnName("error_message").HasColumnType("varchar(1000)");
        builder.Property(d => d.StartedAt).HasColumnName("started_at").HasColumnType("timestamptz");
        builder.Property(d => d.CompletedAt).HasColumnName("completed_at").HasColumnType("timestamptz");
        builder.Property(d => d.UsedAssetReferenceId).HasColumnName("used_asset_reference_id").HasColumnType("uuid");
        builder.Property(d => d.UsedBibleRevisionId).HasColumnName("used_bible_revision_id").HasColumnType("uuid");
        builder.Property(d => d.DecidedByUserId).HasColumnName("decided_by_user_id").HasColumnType("uuid");
        builder.Property(d => d.DecidedAt).HasColumnName("decided_at").HasColumnType("timestamptz");
        builder.Property(d => d.RowVersion).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        builder.Property(d => d.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(d => d.CreatedBy).HasColumnName("created_by").HasColumnType("varchar(100)");
        builder.Property(d => d.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Property(d => d.UpdatedBy).HasColumnName("updated_by").HasColumnType("varchar(100)");
        builder.Ignore(d => d.IsDeleted);
        builder.Ignore(d => d.DeletedAt);
        builder.Ignore(d => d.DeletedBy);
        builder.Ignore(d => d.IsFinished);
        builder.Ignore(d => d.PanelTarget);

        builder.HasIndex(d => new { d.PanelId, d.Status }).HasDatabaseName("ix_ai_image_drafts_panel_status");
        builder.HasIndex(d => new { d.BibleEntryId, d.Status }).HasDatabaseName("ix_ai_image_drafts_bible_entry_status");
        // Worker lấy job theo thứ tự tạo trong hàng đợi
        builder.HasIndex(d => new { d.Status, d.CreatedAt }).HasDatabaseName("ix_ai_image_drafts_status_created");
        builder.HasIndex(d => new { d.WorkspaceId, d.Sha256 }).HasDatabaseName("ix_ai_image_drafts_workspace_sha256");
    }
}

/// <summary>Lượt "Tải PNG gốc" của nháp AI (TASK-425.27). Không khoá ngoại, như các cột tham chiếu chéo aggregate khác.</summary>
internal sealed class AiImageDraftDownloadConfiguration : IEntityTypeConfiguration<AiImageDraftDownload>
{
    public void Configure(EntityTypeBuilder<AiImageDraftDownload> builder)
    {
        builder.ToTable("ai_image_draft_downloads");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(d => d.WorkspaceId).HasColumnName("workspace_id").HasColumnType("uuid").IsRequired();
        builder.Property(d => d.DraftId).HasColumnName("draft_id").HasColumnType("uuid").IsRequired();
        builder.Property(d => d.PageId).HasColumnName("page_id").HasColumnType("uuid");
        builder.Property(d => d.PanelId).HasColumnName("panel_id").HasColumnType("uuid");
        builder.Property(d => d.PipelineStageId).HasColumnName("pipeline_stage_id").HasColumnType("uuid").IsRequired();
        builder.Property(d => d.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(d => d.ConsumedByAssetReferenceId).HasColumnName("consumed_by_asset_reference_id").HasColumnType("uuid");

        builder.Property(d => d.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(d => d.CreatedBy).HasColumnName("created_by").HasColumnType("varchar(100)");
        builder.Property(d => d.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Property(d => d.UpdatedBy).HasColumnName("updated_by").HasColumnType("varchar(100)");
        builder.Ignore(d => d.IsDeleted);
        builder.Ignore(d => d.DeletedAt);
        builder.Ignore(d => d.DeletedBy);

        // Lần tải lên tìm lượt tải đang chờ của chính người đó ở (trang, bước)
        builder.HasIndex(d => new { d.UserId, d.PageId, d.PipelineStageId, d.ConsumedByAssetReferenceId })
               .HasDatabaseName("ix_ai_image_draft_downloads_pending");
    }
}

internal sealed class AiPageReviewConfiguration : IEntityTypeConfiguration<AiPageReview>
{
    public void Configure(EntityTypeBuilder<AiPageReview> builder)
    {
        builder.ToTable("ai_page_reviews");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(r => r.WorkspaceId).HasColumnName("workspace_id").HasColumnType("uuid").IsRequired();
        builder.Property(r => r.SeriesId).HasColumnName("series_id").HasColumnType("uuid").IsRequired();
        builder.Property(r => r.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid");
        builder.Property(r => r.PageId).HasColumnName("page_id").HasColumnType("uuid");
        builder.Property(r => r.Decision).HasColumnName("decision").HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<AiPageReviewDecision>(v)).IsRequired();
        builder.Property(r => r.Note).HasColumnName("note").HasColumnType("varchar(2000)");
        builder.Property(r => r.ReviewedByUserId).HasColumnName("reviewed_by_user_id").HasColumnType("uuid").IsRequired();

        builder.Property(r => r.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(r => r.CreatedBy).HasColumnName("created_by").HasColumnType("varchar(100)");
        builder.Property(r => r.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Property(r => r.UpdatedBy).HasColumnName("updated_by").HasColumnType("varchar(100)");
        builder.Ignore(r => r.IsDeleted);
        builder.Ignore(r => r.DeletedAt);
        builder.Ignore(r => r.DeletedBy);

        // Quyết định mới nhất của từng trang trong chương
        builder.HasIndex(r => new { r.ChapterId, r.PageId, r.CreatedAt }).HasDatabaseName("ix_ai_page_reviews_chapter_page_created");
    }
}

/// <summary>Sự kiện nộp / rút chương ảnh AI (Plan 19 §6). Chỉ thêm, không khoá ngoại như các bảng AI khác.</summary>
internal sealed class AiChapterSubmissionConfiguration : IEntityTypeConfiguration<AiChapterSubmission>
{
    public void Configure(EntityTypeBuilder<AiChapterSubmission> builder)
    {
        builder.ToTable("ai_chapter_submissions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(s => s.WorkspaceId).HasColumnName("workspace_id").HasColumnType("uuid").IsRequired();
        builder.Property(s => s.SeriesId).HasColumnName("series_id").HasColumnType("uuid").IsRequired();
        builder.Property(s => s.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid").IsRequired();
        builder.Property(s => s.Action).HasColumnName("action").HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<AiChapterSubmissionAction>(v)).IsRequired();
        builder.Property(s => s.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(s => s.PageVersionsJson).HasColumnName("page_versions").HasColumnType("jsonb");

        builder.Property(s => s.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(s => s.CreatedBy).HasColumnName("created_by").HasColumnType("varchar(100)");
        builder.Property(s => s.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Property(s => s.UpdatedBy).HasColumnName("updated_by").HasColumnType("varchar(100)");
        builder.Ignore(s => s.IsDeleted);
        builder.Ignore(s => s.DeletedAt);
        builder.Ignore(s => s.DeletedBy);

        builder.HasIndex(s => new { s.ChapterId, s.CreatedAt }).HasDatabaseName("ix_ai_chapter_submissions_chapter_created");
    }
}
