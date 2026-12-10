using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Content;

internal sealed class SeriesConfiguration : IEntityTypeConfiguration<Series>
{
    public void Configure(EntityTypeBuilder<Series> builder)
    {
        builder.ToTable("series");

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

        builder.Property(s => s.DefaultSplitMode)
               .HasColumnName("default_split_mode")
               .HasColumnType("varchar(20)")
               .HasConversion<string>();
        builder.Property(s => s.AllowSoloCreatorReview).HasColumnName("allow_solo_creator_review").HasColumnType("boolean").HasDefaultValue(false).IsRequired();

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

        // Task 8: Typography Presets — 1:N
        builder.HasMany(s => s.TypographyPresets)
               .WithOne(p => p.Series)
               .HasForeignKey(p => p.SeriesId)
               .OnDelete(DeleteBehavior.Cascade);

        // Task 9: Consistency Rules — 1:N
        builder.HasMany(s => s.ConsistencyRules)
               .WithOne(r => r.Series)
               .HasForeignKey(r => r.SeriesId)
               .OnDelete(DeleteBehavior.Cascade);
    }
}
