using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Workflow;

internal sealed class ChangeRequestConfiguration : IEntityTypeConfiguration<ChangeRequest>
{
    public void Configure(EntityTypeBuilder<ChangeRequest> builder)
    {
        builder.ToTable("change_requests");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id)
               .HasColumnName("id")
               .HasColumnType("uuid")
               .ValueGeneratedNever();

        builder.Property(c => c.AssignmentId)
               .HasColumnName("assignment_id")
               .HasColumnType("uuid");
        builder.HasIndex(c => c.AssignmentId)
               .HasDatabaseName("ix_change_requests_assignment_id");

        // REV-01 lưới V3: yêu cầu sửa gắn ô (công đoạn × trang); đúng một trong assignment_id / stage_task_id
        builder.Property(c => c.StageTaskId)
               .HasColumnName("stage_task_id")
               .HasColumnType("uuid");
        builder.HasIndex(c => new { c.StageTaskId, c.Status })
               .HasDatabaseName("ix_change_requests_stage_task_status");
        builder.ToTable(t => t.HasCheckConstraint("ck_change_requests_one_work_item",
            "num_nonnulls(assignment_id, stage_task_id) = 1"));

        builder.Property(c => c.ChapterId)
               .HasColumnName("chapter_id")
               .HasColumnType("uuid")
               .IsRequired();
        builder.HasIndex(c => new { c.ChapterId, c.Status })
               .HasDatabaseName("ix_change_requests_chapter_status");

        builder.Property(c => c.AssetReferenceId)
               .HasColumnName("asset_reference_id")
               .HasColumnType("uuid");
        builder.HasIndex(c => c.AssetReferenceId)
               .HasDatabaseName("ix_change_requests_asset_reference_id");

        builder.Property(c => c.PanelId)
               .HasColumnName("panel_id")
               .HasColumnType("uuid");

        builder.Property(c => c.GroupId)
               .HasColumnName("group_id")
               .HasColumnType("uuid");
        builder.HasIndex(c => c.GroupId)
               .HasDatabaseName("ix_change_requests_group_id");

        builder.Property(c => c.Layer)
               .HasColumnName("layer")
               .HasColumnType("varchar(20)")
               .HasConversion(
                   v => v.ToString(),
                   v => Enum.Parse<ChangeRequestLayer>(v))
               .IsRequired();

        builder.Property(c => c.Reason)
               .HasColumnName("reason")
               .HasColumnType("varchar(40)")
               .HasConversion<string>()
               .HasDefaultValue(ChangeRequestReason.None)
               .IsRequired();

        // Không khóa ngoại tới scene/script_line: Writer có thể xoá dòng khi sửa, yêu cầu sửa vẫn phải giữ làm lịch sử
        // (BR-01); quoted_text lưu nguyên văn tại lần nộp.
        builder.Property(c => c.SceneId)
               .HasColumnName("scene_id")
               .HasColumnType("uuid");

        builder.Property(c => c.ScriptLineId)
               .HasColumnName("script_line_id")
               .HasColumnType("uuid");
        builder.HasIndex(c => c.ScriptLineId)
               .HasDatabaseName("ix_change_requests_script_line_id");

        builder.Property(c => c.QuotedText)
               .HasColumnName("quoted_text")
               .HasColumnType("text");

        builder.Property(c => c.LanguageCode)
               .HasColumnName("language_code")
               .HasColumnType("varchar(10)");

        builder.Property(c => c.SubmissionId)
               .HasColumnName("submission_id")
               .HasColumnType("uuid");
        builder.HasIndex(c => c.SubmissionId)
               .HasDatabaseName("ix_change_requests_submission_id");

        builder.Property(c => c.ResponsibleUserId)
               .HasColumnName("responsible_user_id")
               .HasColumnType("uuid")
               .IsRequired();

        builder.Property(c => c.CreatedByUserId)
               .HasColumnName("created_by_user_id")
               .HasColumnType("uuid")
               .IsRequired();

        builder.Property(c => c.Description)
               .HasColumnName("description")
               .HasColumnType("text")
               .IsRequired();

        builder.Property(c => c.RegionJson)
               .HasColumnName("region_json")
               .HasColumnType("jsonb");

        builder.Property(c => c.DueDate)
               .HasColumnName("due_date")
               .HasColumnType("timestamptz");

        builder.Property(c => c.Status)
               .HasColumnName("status")
               .HasColumnType("varchar(30)")
               .HasConversion(
                   v => v.ToString(),
                   v => Enum.Parse<ChangeRequestStatus>(v))
               .IsRequired();

        builder.Property(c => c.ResolutionNote)
               .HasColumnName("resolution_note")
               .HasColumnType("text");

        builder.Property(c => c.ResolvedAt)
               .HasColumnName("resolved_at")
               .HasColumnType("timestamptz");

        builder.Property(c => c.ReviewerComment)
               .HasColumnName("reviewer_comment")
               .HasColumnType("text");

        builder.Property(c => c.ClosedByUserId)
               .HasColumnName("closed_by_user_id")
               .HasColumnType("uuid");

        builder.Property(c => c.ClosedAt)
               .HasColumnName("closed_at")
               .HasColumnType("timestamptz");

        builder.Property(c => c.ObjectionReason)
               .HasColumnName("objection_reason")
               .HasColumnType("text");

        builder.Property(c => c.ObjectedAt)
               .HasColumnName("objected_at")
               .HasColumnType("timestamptz");

        builder.Property(c => c.DisputeRound)
               .HasColumnName("dispute_round")
               .HasColumnType("integer")
               .HasDefaultValue(0)
               .IsRequired();

        builder.Property(c => c.KeptAt)
               .HasColumnName("kept_at")
               .HasColumnType("timestamptz");

        builder.Property(c => c.KeepReason)
               .HasColumnName("keep_reason")
               .HasColumnType("text");

        builder.Property(c => c.CreatedAt)
               .HasColumnName("created_at")
               .HasColumnType("timestamptz")
               .IsRequired();

        builder.Property(c => c.UpdatedAt)
               .HasColumnName("updated_at")
               .HasColumnType("timestamptz");

        builder.HasOne<Assignment>()
               .WithMany()
               .HasForeignKey(c => c.AssignmentId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<StageTask>()
               .WithMany()
               .HasForeignKey(c => c.StageTaskId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Submission>()
               .WithMany()
               .HasForeignKey(c => c.SubmissionId)
               .OnDelete(DeleteBehavior.SetNull);
    }
}
