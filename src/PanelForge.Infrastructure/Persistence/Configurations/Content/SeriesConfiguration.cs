using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

internal sealed class SeriesConfiguration : IEntityTypeConfiguration<Series>
{
    public void Configure(EntityTypeBuilder<Series> builder)
    {
        builder.ToTable("series", t => t.HasCheckConstraint("ck_series_ai_tries_per_page_stage",
            "ai_tries_per_page_stage BETWEEN 1 AND 50"));
        builder.Property(s => s.AiTriesPerPageStage).HasColumnName("ai_tries_per_page_stage").HasDefaultValue(5);

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id)
               .HasColumnName("id")
               .HasColumnType("uuid")
               .ValueGeneratedNever();

        builder.Property(s => s.WorkspaceId)
               .HasColumnName("workspace_id")
               .HasColumnType("uuid")
               .IsRequired();
        builder.HasIndex(s => s.WorkspaceId)
               .HasDatabaseName("ix_series_workspace_id");

        builder.Property(s => s.Title)
               .HasColumnName("title")
               .HasColumnType("varchar(500)")
               .IsRequired();

        builder.Property(s => s.Synopsis)
               .HasColumnName("synopsis")
               .HasColumnType("text");

        builder.Property(s => s.Logline).HasColumnName("logline").HasColumnType("varchar(200)");
        builder.Property(s => s.Teaser).HasColumnName("teaser").HasColumnType("varchar(300)");
        builder.Property(s => s.AgeRating).HasColumnName("age_rating").HasColumnType("varchar(10)");

        builder.Property(s => s.CoverImageSha256)
               .HasColumnName("cover_image_sha256")
               .HasColumnType("varchar(64)");

        builder.Property(s => s.AvatarImageSha256)
               .HasColumnName("avatar_image_sha256")
               .HasColumnType("varchar(64)");

        builder.Property(s => s.IsCompleted).HasColumnName("is_completed").HasColumnType("boolean").HasDefaultValue(false).IsRequired();

        builder.Property(s => s.AllowSoloCreatorReview).HasColumnName("allow_solo_creator_review").HasColumnType("boolean").HasDefaultValue(false).IsRequired();
        builder.Property(s => s.AiEnabled).HasColumnName("ai_enabled").HasColumnType("boolean").HasDefaultValue(true).IsRequired();
        // Không đặt HasDefaultValue: giá trị 0 (tắt nhắc) trùng mặc định CLR sẽ bị EF bỏ qua khi insert. Dòng cũ lấy 7 từ migration.
        builder.Property(s => s.ScriptPoolReminderDays).HasColumnName("script_pool_reminder_days").HasColumnType("integer").IsRequired();

        builder.Property(s => s.OriginalLanguage)
               .HasColumnName("original_language")
               .HasColumnType("varchar(10)")
               .HasDefaultValue(ContentLanguages.Original)
               .IsRequired();

        builder.Property(s => s.ReleaseLanguages)
               .HasColumnName("release_languages")
               .HasColumnType("jsonb")
               .HasDefaultValueSql("'[\"vi\",\"en\",\"ja\"]'::jsonb")
               .HasConversion(
                   v => System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
                   v => System.Text.Json.JsonSerializer.Deserialize<List<string>>(v, (System.Text.Json.JsonSerializerOptions?)null) ?? new List<string>())
               .IsRequired();

        builder.Property(s => s.BannerImageSha256)
               .HasColumnName("banner_image_sha256")
               .HasColumnType("varchar(64)");

        builder.Property(s => s.StoryArc)
               .HasColumnName("story_arc")
               .HasColumnType("text");

        builder.Property(s => s.AiImageLevel)
               .HasColumnName("ai_image_level")
               .HasColumnType("varchar(20)")
               .HasConversion(
                   v => v.ToString(),
                   v => Enum.Parse<AiImageLevel>(v))
               .IsRequired();

        builder.Property(s => s.ColorMode)
               .HasColumnName("color_mode")
               .HasColumnType("varchar(20)")
               .HasConversion(
                   v => v.ToString(),
                   v => Enum.Parse<SeriesColorMode>(v))
               .HasDefaultValue(SeriesColorMode.Monochrome)
               .IsRequired();

        builder.Property(s => s.ReviewerLockPolicy)
               .HasColumnName("reviewer_lock_policy")
               .HasColumnType("varchar(24)")
               .HasConversion(
                   v => v.ToString(),
                   v => Enum.Parse<ReviewerLockPolicy>(v))
               .HasDefaultValue(ReviewerLockPolicy.SeriesScoped)
               .IsRequired();

        builder.Property(s => s.SlaPreset)
               .HasColumnName("sla_preset")
               .HasColumnType("varchar(16)")
               .HasConversion(
                   v => v.ToString(),
                   v => Enum.Parse<SlaPreset>(v))
               .HasDefaultValue(SlaPreset.Monthly)
               .IsRequired();

        builder.Property(s => s.ColorFirstPageCount)
               .HasColumnName("color_first_page_count")
               .HasColumnType("integer");

        builder.Property(s => s.AiReviewMode)
               .HasColumnName("ai_review_mode")
               .HasColumnType("varchar(20)")
               .HasConversion(
                   v => v.ToString(),
                   v => Enum.Parse<AiReviewMode>(v))
               .IsRequired();

        builder.Property(s => s.AiImageProvider).HasColumnName("ai_image_provider").HasColumnType("varchar(20)");
        builder.Property(s => s.AiImageModel).HasColumnName("ai_image_model").HasColumnType("varchar(200)");
        builder.Property(s => s.AiImageFallbackModel).HasColumnName("ai_image_fallback_model").HasColumnType("varchar(200)");

        builder.Property(s => s.ReadingDirection)
               .HasColumnName("reading_direction")
               .HasColumnType("varchar(20)")
               .HasConversion(
                   v => v.ToString(),
                   v => Enum.Parse<ReadingDirection>(v))
               .IsRequired();

        builder.Property(s => s.ReaderLayout)
               .HasColumnName("reader_layout")
               .HasColumnType("varchar(20)")
               .HasConversion(
                   v => v.ToString(),
                   v => Enum.Parse<ReaderLayout>(v))
               .IsRequired();

        builder.Property(s => s.Genre)
               .HasColumnName("genre")
               .HasColumnType("varchar(100)")
               .HasDefaultValue("Action")
               .IsRequired();

        builder.Property(s => s.Format)
               .HasColumnName("format")
               .HasColumnType("varchar(50)")
               .HasDefaultValue("Manga")
               .IsRequired();

        builder.Property(s => s.ReleaseScheduleJson)
               .HasColumnName("release_schedule_json")
               .HasColumnType("jsonb");

        builder.Property(s => s.CreatedAt)
               .HasColumnName("created_at")
               .HasColumnType("timestamptz")
               .IsRequired();

        builder.Property(s => s.OwnershipMode)
               .HasColumnName("ownership_mode")
               .HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<SeriesOwnershipMode>(v))
               .HasDefaultValue(SeriesOwnershipMode.Studio)
               .IsRequired();
        builder.Property(s => s.SourceSeriesId).HasColumnName("source_series_id").HasColumnType("uuid");
        // COL-10: Series phía Studio sống độc lập với bản gốc
        builder.HasOne<Series>().WithMany().HasForeignKey(s => s.SourceSeriesId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(s => s.SourceSeriesId).HasDatabaseName("ix_series_source_series_id");
        builder.Property(s => s.OriginAuthorUserId).HasColumnName("origin_author_user_id").HasColumnType("uuid");
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.OriginAuthorUserId).OnDelete(DeleteBehavior.Restrict);

        builder.Property(s => s.PipelineDefinitionId)
               .HasColumnName("pipeline_definition_id")
               .HasColumnType("uuid");

        builder.HasMany(s => s.Chapters)
               .WithOne(c => c.Series)
               .HasForeignKey(c => c.SeriesId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(s => s.Bible)
               .WithOne(b => b.Series)
               .HasForeignKey<SeriesBible>(b => b.SeriesId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(s => s.PipelineDefinition)
               .WithOne(p => p.Series)
               .HasForeignKey<PipelineDefinition>(p => p.SeriesId)
               .OnDelete(DeleteBehavior.SetNull);
    }
}
