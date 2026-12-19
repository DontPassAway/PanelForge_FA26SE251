using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Persistence.Seeders;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.TaskGrid;

/// <summary>TASK-77.10: seed dev chạy trên DB trống theo đúng thứ tự Program.cs và chỉ sinh trạng thái đạt được qua Gate 1.</summary>
public sealed class DemoProductionSeederTests
{
    private static readonly Guid Artist = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Letterer = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static async Task<PanelForgeDbContext> SeedEmptyDbAsync()
    {
        var db = InMemoryDb.Create();
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Returns("hash");
        await MasterDataSeeder.SeedAsync(db);
        await DevUserSeeder.SeedAsync(db, hasher.Object);
        await PaymentDemoSeeder.SeedAsync(db);
        await DemoPipelineSeeder.EnsureAsync(db);
        await DemoComicSeeder.SeedAsync(db, Mock.Of<IPageRepository>(), Mock.Of<IAssetStorage>());
        return db;
    }

    [Fact]
    public async Task SeedOnEmptyDb_KeepsEveryInProductionChapterFrozen()
    {
        var db = await SeedEmptyDbAsync();

        var chapters = await db.Chapters.IgnoreQueryFilters().ToListAsync();
        chapters.Should().Contain(c => c.SeriesId == DemoProductionSeeder.SeriesId && c.Status == ChapterStatus.InProduction);
        chapters.Where(c => c.Status != ChapterStatus.PreProduction)
            .Should().OnlyContain(c => c.ScriptStatus == ScriptStatus.Frozen && c.IsScriptFrozen);

        var frozen = chapters.Single(c => c.SeriesId == DemoProductionSeeder.SeriesId && c.Status == ChapterStatus.InProduction);
        var version = await db.ScriptVersions.SingleAsync(v => v.Id == frozen.LastSubmittedVersionId);
        version.SubmittedAt.Should().NotBeNull();
        version.LineCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task SeedOnEmptyDb_ChapterTitlesHaveNoNumberPrefix()
    {
        var db = await SeedEmptyDbAsync();

        var titles = await db.Chapters.IgnoreQueryFilters().Select(c => c.Title).ToListAsync();
        titles.Should().NotBeEmpty().And.OnlyContain(t =>
            !string.IsNullOrWhiteSpace(t) && !t.StartsWith("Chương") && !t.StartsWith("Chuong"));
    }

    [Theory]
    [InlineData("55555555-5555-5555-5555-555555555555")]
    [InlineData("66666666-6666-6666-6666-666666666666")]
    public async Task SeedOnEmptyDb_GivesArtistAndLettererAFrameScopedReworkCell(string userId)
    {
        var db = await SeedEmptyDbAsync();
        var holder = Guid.Parse(userId);

        var lotIds = await db.StageTaskLots.Where(l => l.AssigneeUserId == holder).Select(l => l.Id).ToListAsync();
        var rework = await db.StageTasks
            .Where(t => t.LotId != null && lotIds.Contains(t.LotId.Value) && t.Status == StageTaskStatus.ReworkRequired)
            .ToListAsync();
        rework.Should().NotBeEmpty();

        var cell = rework[0];
        cell.FlaggedPanelIds.Should().ContainSingle();
        var request = await db.ChangeRequests.SingleAsync(r => r.StageTaskId == cell.Id);
        request.Status.Should().Be(ChangeRequestStatus.Open);
        request.ResponsibleUserId.Should().Be(holder);
        request.PanelId.Should().Be(cell.FlaggedPanelIds[0]);
        (await db.Panels.SingleAsync(p => p.Id == request.PanelId)).PageId.Should().Be(cell.PageId!.Value);
        request.Layer.Should().Be(holder == Letterer ? ChangeRequestLayer.Lettering : ChangeRequestLayer.Artwork);
    }

    [Fact]
    public async Task SeedOnEmptyDb_EverySubmittedPencilCellHasAWholePageSketch()
    {
        var db = await SeedEmptyDbAsync();

        var pencilStageIds = await db.PipelineStages
            .Where(s => s.PipelineDefinition.SeriesId == DemoProductionSeeder.SeriesId && s.Slug == "pencil")
            .Select(s => s.Id).ToListAsync();
        var submittedPencil = await db.StageTasks
            .Where(t => pencilStageIds.Contains(t.PipelineStageId) && t.Status != StageTaskStatus.Assigned)
            .ToListAsync();
        submittedPencil.Should().HaveCount(2)
            .And.Contain(t => t.Status == StageTaskStatus.Approved);

        foreach (var cell in submittedPencil)
        {
            var sketch = await db.AssetReferences.SingleAsync(r => r.PageId == cell.PageId && r.PipelineStageId == cell.PipelineStageId);
            sketch.PanelId.Should().BeNull();
            sketch.UploadedByUserId.Should().Be(Artist);
            (await db.Assets.SingleAsync(a => a.Id == sketch.AssetId)).ContentType.Should().Be("image/png");
        }
    }

    [Fact]
    public async Task SeedOnEmptyDb_EveryPageFrameLayoutIsReadableForAiDrawing()
    {
        var db = await SeedEmptyDbAsync();
        const string model = "gemini-2.5-flash-image";
        var credential = new ResolvedAiCredential(Guid.NewGuid(), ImageProviders.Gemini, "", model, null, null);
        var canvases = AiImageModels.Capabilities(new AiImageModelChoice([new AiImageAttempt(credential, model, false)], false)).Canvases;

        var pages = await db.Pages.IgnoreQueryFilters()
            .Where(p => db.Chapters.IgnoreQueryFilters().Any(c => c.Id == p.ChapterId && c.SeriesId == DemoProductionSeeder.SeriesId))
            .ToListAsync();
        pages.Should().NotBeEmpty();
        foreach (var page in pages)
        {
            var panels = await db.Panels.IgnoreQueryFilters().Where(p => p.PageId == page.Id).ToListAsync();
            var result = PageGeometry.Read(page.WidthPx, page.HeightPx, panels, canvases);
            result.IsSuccess.Should().BeTrue($"page {page.Id}: {result.ErrorCode}");
            result.Value!.Slots.Should().HaveCount(panels.Count);
        }
    }

    [Fact]
    public async Task SeedTwice_DoesNotDuplicateProductionSeries()
    {
        var db = await SeedEmptyDbAsync();

        (await DemoProductionSeeder.SeedAsync(db, Mock.Of<IPageRepository>(), Mock.Of<IAssetStorage>())).Should().BeFalse();
        (await db.Chapters.CountAsync(c => c.SeriesId == DemoProductionSeeder.SeriesId)).Should().Be(2);
        (await db.StageTaskLots.CountAsync(l => l.AssigneeUserId == Artist)).Should().Be(2);
    }
}
