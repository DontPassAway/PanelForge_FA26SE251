using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Configurations.Story;

internal sealed class PlotThreadConfiguration : IEntityTypeConfiguration<PlotThread>
{
    public void Configure(EntityTypeBuilder<PlotThread> builder)
    {
        builder.ToTable("plot_threads");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(t => t.RowVersion)
               .HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        builder.Property(t => t.SeriesId).HasColumnName("series_id").HasColumnType("uuid").IsRequired();
        builder.HasOne<Series>().WithMany().HasForeignKey(t => t.SeriesId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(t => t.SeriesId).HasDatabaseName("ix_plot_threads_series_id");

        builder.Property(t => t.Title).HasColumnName("title").HasColumnType($"varchar({PlotThread.TitleMaxLength})").IsRequired();
        builder.Property(t => t.Kind).HasColumnName("kind").HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<PlotThreadKind>(v)).IsRequired();
        builder.Property(t => t.Status).HasColumnName("status").HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<PlotThreadStatus>(v)).IsRequired();

        builder.Property(t => t.OpenedInChapterId).HasColumnName("opened_in_chapter_id").HasColumnType("uuid").IsRequired();
        builder.HasOne<Chapter>().WithMany().HasForeignKey(t => t.OpenedInChapterId).OnDelete(DeleteBehavior.NoAction);
        // N1: mọi cột số chương là decimal(5,1)
        builder.Property(t => t.PlannedPayoffChapter).HasColumnName("planned_payoff_chapter").HasColumnType("numeric(5,1)");
        builder.Property(t => t.ResolvedInChapterId).HasColumnName("resolved_in_chapter_id").HasColumnType("uuid");
        builder.HasOne<Chapter>().WithMany().HasForeignKey(t => t.ResolvedInChapterId).OnDelete(DeleteBehavior.NoAction);
        builder.Property(t => t.ResolvedByBeatId).HasColumnName("resolved_by_beat_id").HasColumnType("uuid");
        builder.Property(t => t.OwnerUserId).HasColumnName("owner_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(t => t.AbandonReason).HasColumnName("abandon_reason").HasColumnType($"varchar({PlotThread.ReasonMaxLength})");
        builder.Property(t => t.ReopenReason).HasColumnName("reopen_reason").HasColumnType($"varchar({PlotThread.ReasonMaxLength})");

        builder.HasMany(t => t.Beats).WithOne().HasForeignKey(b => b.ThreadId).OnDelete(DeleteBehavior.Cascade);
        builder.Ignore(t => t.LiveBeats);
        builder.Ignore(t => t.HasLivePayoff);
    }
}

internal sealed class PlotThreadBeatConfiguration : IEntityTypeConfiguration<PlotThreadBeat>
{
    public void Configure(EntityTypeBuilder<PlotThreadBeat> builder)
    {
        builder.ToTable("plot_thread_beats");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(b => b.ThreadId).HasColumnName("thread_id").HasColumnType("uuid").IsRequired();
        builder.HasIndex(b => b.ThreadId).HasDatabaseName("ix_plot_thread_beats_thread_id");
        builder.Property(b => b.ChapterId).HasColumnName("chapter_id").HasColumnType("uuid").IsRequired();
        builder.HasOne<Chapter>().WithMany().HasForeignKey(b => b.ChapterId).OnDelete(DeleteBehavior.NoAction);
        builder.HasIndex(b => b.ChapterId).HasDatabaseName("ix_plot_thread_beats_chapter_id");
        // Không FK: dòng bị xoá (mềm) thì dấu mốc vẫn giữ QuotedText
        builder.Property(b => b.ScriptLineId).HasColumnName("script_line_id").HasColumnType("uuid");
        builder.Property(b => b.QuotedText).HasColumnName("quoted_text").HasColumnType($"varchar({PlotThreadBeat.QuoteMaxLength})");
        builder.Property(b => b.BeatKind).HasColumnName("beat_kind").HasColumnType("varchar(20)")
               .HasConversion(v => v.ToString(), v => Enum.Parse<PlotBeatKind>(v)).IsRequired();
        builder.Property(b => b.CreatedBy).HasColumnName("created_by").HasColumnType("uuid").IsRequired();
        builder.Property(b => b.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(b => b.RetractedAt).HasColumnName("retracted_at").HasColumnType("timestamptz");
        builder.Property(b => b.RetractedBy).HasColumnName("retracted_by").HasColumnType("uuid");
        builder.Property(b => b.RetractedReason).HasColumnName("retracted_reason").HasColumnType($"varchar({PlotThread.ReasonMaxLength})");
        builder.Ignore(b => b.IsLive);
    }
}

internal sealed class PlotThreadEntryLinkConfiguration : IEntityTypeConfiguration<PlotThreadEntryLink>
{
    public void Configure(EntityTypeBuilder<PlotThreadEntryLink> builder)
    {
        builder.ToTable("plot_thread_entry_links");
        builder.HasKey(x => new { x.ThreadId, x.BibleEntryId });
        builder.Property(x => x.ThreadId).HasColumnName("thread_id").HasColumnType("uuid");
        builder.Property(x => x.BibleEntryId).HasColumnName("bible_entry_id").HasColumnType("uuid");
        builder.HasOne<PlotThread>().WithMany().HasForeignKey(x => x.ThreadId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<BibleEntry>().WithMany().HasForeignKey(x => x.BibleEntryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.BibleEntryId).HasDatabaseName("ix_plot_thread_entry_links_bible_entry_id");
    }
}
