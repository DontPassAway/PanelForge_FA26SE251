using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.AI.Gateway;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Commands.CreateAiPageDraft;
using PanelForge.Application.Features.AiImages.Commands.CreateBibleAiImageDraft;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Application.Features.AiImages.Queries.PageDrafts;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using PanelForge.UnitTests.Integration;
using Xunit;

namespace PanelForge.UnitTests.Application.AiImages;

public sealed class AiPageBibleTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private static readonly string Image = "data:image/png;base64," + Convert.ToBase64String(MockImageGenerator.Png1x1);
    private Task<Result<AiImageDraftDto>> Create(PageSeed s) =>
        new CreateAiPageDraftCommandHandler(_db, new WorkspaceAuthorizationService(_db), PageSeed.Keys(), new(),
            Mock.Of<IAssetStorage>()).Handle(s.Command, default);

    private Task<Result<AiPageEstimateDto>> Estimate(PageSeed s) =>
        new GetAiImageEstimateQueryHandler(_db, new WorkspaceAuthorizationService(_db), PageSeed.Keys(), new())
            .Handle(new(s.Chapter.Id, s.Page.Id, s.Stage.Id, s.Artist), default);

    private (BibleEntry Entry, BibleEntryRevision Main, BibleEntryRevision Child) AddCharacter(PageSeed s)
    {
        var bible = SeriesBible.Create(s.Series.Id, s.Series.WorkspaceId, "Bible");
        var entry = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "Raincoat", referenceImageUrl: "legacy");
        var main = entry.AddRevision("Main", "{}", "hash", isInitialVersion: true);
        main.SubmitConcept(s.Artist, Image, null);
        main.Lock(s.Producer);
        var child = entry.AddRevision("Child", "{}", "hash2", stageName: "Child");
        entry.SetDefaultStage(main.StageName);
        _db.AddRange(bible, entry);
        Link(s, s.Panel, entry);
        return (entry, main, child);
    }

    private void Link(PageSeed s, Panel panel, BibleEntry entry)
    {
        var line = ScriptLine.Create(s.Chapter.Id, panel.ReadingOrder, stageDirection: "Run", kind: ScriptLineKind.Action);
        line.AssignToPanel(panel.Id);
        _db.AddRange(line, ScriptLineBibleLink.Create(line.Id, entry.Id));
    }

    [Theory]
    [InlineData("panel")]
    [InlineData("chapter")]
    [InlineData("default")]
    public async Task FirstSelectedVariantMustHaveCanon_NoFallbackToAnotherLockedVariant(string tier)
    {
        var s = await PageSeed.CreateAsync(_db);
        var (entry, main, child) = AddCharacter(s);
        if (tier == "panel")
        {
            _db.Add(PanelBibleVariant.Create(s.Panel.Id, entry.Id, child.Id, s.Artist));
            _db.Add(ChapterBibleBinding.Create(s.Chapter.Id, entry.Id, main.Id, default));
        }
        else if (tier == "chapter") _db.Add(ChapterBibleBinding.Create(s.Chapter.Id, entry.Id, child.Id, default));
        else entry.SetDefaultStage(child.StageName);
        await _db.SaveChangesAsync();

        var block = Assert.Single((await Estimate(s)).Value!.MissingVariants);
        Assert.Equal(entry.Id, block.EntryId);
        Assert.Equal(child.Id, block.RevisionId);
        Assert.Equal("Child", block.VariantName);
        Assert.Contains(s.Panel.Id, block.PanelIds!);
        Assert.Equal(ResultErrorCodes.AiSheetMissing, (await Create(s)).ErrorCode);
        var vision = await BibleImageReader.PickSheetsAsync(_db, s.Panel.Id, s.Chapter.Id, [entry], default, requireCanon: false);
        Assert.Equal(tier == "default" ? Image : "legacy", vision[entry.Id].Url);
    }

    [Fact]
    public async Task DefaultVariant_UsesLockedRevisionWhileNextVersionIsBeingEdited()
    {
        var s = await PageSeed.CreateAsync(_db);
        var (entry, main, _) = AddCharacter(s);
        var next = entry.AddRevision("Editing", "{}", "hash-v2", stageName: main.StageName);
        await _db.SaveChangesAsync();
        Assert.Equal(2, next.VersionNumber);
        Assert.False(next.IsLocked);

        var result = await Create(s);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        var draft = await _db.AiImageDrafts.SingleAsync();
        var snapshot = PageDraftSnapshot.Read(draft.GeometrySnapshotJson).Value!;
        Assert.Equal(main.Id, Assert.Single(snapshot.Sheets).RevisionId);
    }

    [Fact]
    public async Task Estimate_AddsSelfCheckTokens_FromHistory_AndTellsWhenAutoRedrawFits()
    {
        var s = await PageSeed.CreateAsync(_db);
        await _db.SaveChangesAsync();
        var empty = (await Estimate(s)).Value!;
        Assert.Equal(0L, empty.SelfCheckTokens);
        Assert.False(empty.MayAutoRedraw);

        var (entry, _, child) = AddCharacter(s);
        await _db.SaveChangesAsync();
        var first = (await Estimate(s)).Value!;
        Assert.Equal(3500L, first.SelfCheckTokens);
        Assert.True(first.MayAutoRedraw);
        Assert.Equal(empty.ReservedTokens, first.ReservedTokens);

        foreach (var (workspace, tokens) in new[] { (s.Series.WorkspaceId, 3000L), (s.Series.WorkspaceId, 5000L), (Guid.NewGuid(), 90_000L) })
            _db.Add(AiUsageRecord.Create(workspace, "Consistency.ImageConsistencyCheck", "gemini", AiUsageStatus.Succeeded, promptTokens: tokens));
        // Chỉ còn một lượt: không đủ chỗ cho lần tự vẽ lại
        _db.Entry(s.Series).Property(x => x.AiTriesPerPageStage).CurrentValue = 1;
        await _db.SaveChangesAsync();
        var last = (await Estimate(s)).Value!;
        Assert.Equal(4000L, last.SelfCheckTokens);
        Assert.False(last.MayAutoRedraw);

        // Hai biến thể của một nhân vật trên cùng trang: bước tự kiểm bỏ qua nên không tính token
        child.SubmitConcept(s.Artist, Image, null);
        child.Lock(s.Producer);
        var second = Panel.Create(s.Page.Id, 2, 2, """{"unit":"px","x":50,"y":800,"width":900,"height":600}""");
        _db.AddRange(second, PanelBibleVariant.Create(second.Id, entry.Id, child.Id, s.Artist));
        Link(s, second, entry);
        await _db.SaveChangesAsync();
        Assert.Equal(0L, (await Estimate(s)).Value!.SelfCheckTokens);
    }

    [Fact]
    public async Task Snapshot_RoundTripsOrderedVariantsAndPanelNumbers()
    {
        var s = await PageSeed.CreateAsync(_db);
        var (entry, main, child) = AddCharacter(s);
        child.SubmitConcept(s.Artist, Image, null);
        child.Lock(s.Producer);
        var second = Panel.Create(s.Page.Id, 2, 2, """{"unit":"px","x":50,"y":800,"width":900,"height":600}""");
        _db.AddRange(second, PanelBibleVariant.Create(second.Id, entry.Id, child.Id, s.Artist));
        Link(s, second, entry);
        await _db.SaveChangesAsync();
        var result = await Create(s);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        var draft = await _db.AiImageDrafts.SingleAsync();
        var snapshot = PageDraftSnapshot.Read(draft.GeometrySnapshotJson).Value!;
        Assert.Equal(draft.LayoutHash, PageGeometry.Hash(snapshot.Geometry));
        Assert.Equal(new Guid?[] { main.Id, child.Id }, snapshot.Sheets.Select(x => x.RevisionId));
        Assert.Equal(new[] { 1, 2 }, snapshot.Sheets.Select(x => Assert.Single(x.PanelNumbers)));
        Assert.All(snapshot.Sheets, x => Assert.Equal(entry.Id, x.EntryId));
        Assert.False(PageDraftSnapshot.Read("{}").IsSuccess);
        Assert.False(PageDraftSnapshot.Read("bad json").IsSuccess);
    }

    [Fact]
    public async Task EstimateChecksMetadataOnly_CreateRequiresReadableBytes()
    {
        var s = await PageSeed.CreateAsync(_db);
        var (_, main, _) = AddCharacter(s);
        _db.Entry(main).Property(r => r.ConceptImageUrl).CurrentValue = "data:image/png;base64,broken";
        await _db.SaveChangesAsync();
        Assert.True((await Estimate(s)).Value!.CanGenerate);
        Assert.Equal(ResultErrorCodes.AiSheetMissing, (await Create(s)).ErrorCode);
        Assert.Empty(_db.AiImageDrafts);
    }

    [Fact]
    public async Task OverBudgetIncludesLocationsAndProps_ReportsNames()
    {
        var s = await PageSeed.CreateAsync(_db);
        var (entry, _, _) = AddCharacter(s);
        var line = _db.ScriptLines.Local.Single();
        foreach (var name in new[] { "Station", "Bag", "Umbrella" })
        {
            var prop = BibleEntry.Create(entry.SeriesBibleId, name == "Station" ? BibleEntryCategory.Location : BibleEntryCategory.Prop,
                name, "blue");
            var rev = prop.AddRevision("one", "{}", "hash", isInitialVersion: true);
            rev.SubmitConcept(s.Artist, Image, null);
            rev.Lock(s.Producer);
            _db.AddRange(prop, ScriptLineBibleLink.Create(line.Id, prop.Id));
        }
        await _db.SaveChangesAsync();
        var reason = Assert.Single((await Estimate(s)).Value!.Reasons);
        Assert.Equal(ResultErrorCodes.AiSheetLimit, reason.Code);
        Assert.Contains(reason.EntryName!, reason.Message);
        Assert.Equal(ResultErrorCodes.AiSheetLimit, (await Create(s)).ErrorCode);
    }

    [Fact]
    public async Task ModelSheet_OnlyAssignedArtist_CanTargetUnlockedVariant()
    {
        var s = await PageSeed.CreateAsync(_db);
        var (entry, main, child) = AddCharacter(s);
        entry.SetDesignAssignee(Guid.NewGuid(), null, s.Producer);
        s.Config.SetImageBlockedTerms(["bad"]);
        await _db.SaveChangesAsync();
        var handler = new CreateBibleAiImageDraftCommandHandler(_db, new WorkspaceAuthorizationService(_db), new(), PageSeed.Keys());
        var cmd = new CreateBibleAiImageDraftCommand(s.Series.Id, entry.Id, s.Artist, null, TargetRevisionId: child.Id);
        Assert.Equal(ResultErrorCodes.Forbidden, (await handler.Handle(cmd, default)).ErrorCode);
        child.SetDesignAssignee(s.Artist, null, s.Producer);
        await _db.SaveChangesAsync();
        Assert.Equal(ResultErrorCodes.NotFound, (await handler.Handle(cmd with { TargetRevisionId = Guid.NewGuid() }, default)).ErrorCode);
        Assert.Equal(ResultErrorCodes.AiBlockedTerms, (await handler.Handle(cmd with { Instruction = "BAD" }, default)).ErrorCode);
        var result = await handler.Handle(cmd, default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        var draft = await _db.AiImageDrafts.SingleAsync();
        Assert.Equal(child.Id, AiImageDraftRules.BibleTarget(draft));
        Assert.Contains(main.Id.ToString(), draft.BibleRevisionIdsJson);
    }
}
