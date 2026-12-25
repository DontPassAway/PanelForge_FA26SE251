using PanelForge.Application.Features.AiImages.Queries.GetPanelAiVersionGraph;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using PanelForge.UnitTests.Integration;
using Xunit;

namespace PanelForge.UnitTests.Application.AiImages;

public sealed class PanelAiVersionGraphTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();

    [Fact]
    public async Task Whole_page_version_is_current_and_page_drafts_are_listed()
    {
        var s = await PageSeed.CreateAsync(_db);
        s.Series.SetPipelineDefinition(s.Stage.PipelineDefinitionId);
        var other = Panel.Create(s.Page.Id, 7, 7);
        AssetReference Art(int version, Guid? panelId, char sha)
        {
            var asset = Asset.Create(s.Series.WorkspaceId, new string(sha, 64), 1, "image/png");
            var art = AssetReference.Create(asset.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id, s.Stage.Id,
                version, null, "art.png", s.Artist, panelId);
            _db.AddRange(asset, art);
            return art;
        }
        // Ảnh khung có version cao hơn vẫn không phải bản hiện hành khi đã có ảnh cả trang
        var panelArt = Art(5, s.Panel.Id, 'a');
        var pageArt = Art(1, null, 'b');
        var pageDraft = AiImageDraft.CreateForPage(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Stage.Id,
            AiImageTool.TextToImage, s.Artist, null, "p", "t", "[]", "[]", null, null, "Gemini", "m", "{}", "hash");
        var patch = AiImageDraft.CreateForPatch(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Stage.Id,
            pageArt.Id, other.Id, AiImageTool.TextToImage, s.Artist, null, "p", "t", "[]", "[]", null, null, "Gemini", "m", "{}", "hash");
        var otherPanelDraft = AiImageDraft.Create(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, other.Id, s.Stage.Id,
            AiImageTool.TextToImage, AiImageDraftPurpose.Draft, false, s.Artist, null, "p", "t", "[]", "[]", null, null, "Gemini", "m");
        _db.AddRange(other, pageDraft, patch, otherPanelDraft);
        await _db.SaveChangesAsync();

        var result = await new GetPanelAiVersionGraphQueryHandler(_db, new WorkspaceAuthorizationService(_db))
            .Handle(new(s.Series.Id, s.Panel.Id, s.Artist), default);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var graph = result.Value!;
        Assert.Equal(s.Panel.BoundingBox, graph.BoundingBox);
        var stage = Assert.Single(graph.Stages);
        Assert.Equal(pageArt.Id, stage.CurrentVersionId);
        Assert.True(stage.Versions.Single(v => v.IsCurrent).IsWholePage);
        Assert.False(stage.Versions.Single(v => v.Id == panelArt.Id).IsWholePage);
        Assert.Equal(new[] { pageDraft.Id, patch.Id }.Order(), stage.Drafts.Select(d => d.Id).Order());
        Assert.All(stage.Drafts, d => Assert.True(d.IsWholePage));
        Assert.Equal(7, stage.Drafts.Single(d => d.Id == patch.Id).PatchPanelNumber);
    }
}
