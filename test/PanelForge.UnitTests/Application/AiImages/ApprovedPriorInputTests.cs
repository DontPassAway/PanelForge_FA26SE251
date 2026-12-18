using FluentAssertions;
using Moq;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Exports;
using PanelForge.UnitTests.Common;
using SkiaSharp;
using Xunit;

namespace PanelForge.UnitTests.Application.AiImages;

public class ApprovedPriorInputTests
{
    private readonly Mock<IPanelForgeDbContext> _db = new();
    private readonly Mock<IAssetStorage> _storage = new();
    private readonly Page _page = Page.CreateNew(Guid.NewGuid(), 3, default, 1200, 1800, 300);
    private readonly PipelineStage _prior = PipelineStage.Create(Guid.NewGuid(), "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist);
    private readonly PipelineStage _target;
    private readonly List<PipelineStage> _stages;
    private readonly List<StageTask> _cells = [];
    private readonly List<StageTaskSubmission> _submissions = [];
    private readonly List<AssetReference> _refs = [];
    private readonly List<Asset> _assets = [];
    private readonly List<Panel> _panels = [];

    public ApprovedPriorInputTests()
    {
        _target = PipelineStage.Create(_prior.PipelineDefinitionId, "Ink", "ink", 3, allowedRole: WorkspaceRole.Artist);
        _stages = [_prior, _target];
        _db.Setup(d => d.PipelineStages).Returns(DbSetMockHelper.CreateDbSetMock(_stages));
        _db.Setup(d => d.StageTasks).Returns(DbSetMockHelper.CreateDbSetMock(_cells));
        _db.Setup(d => d.StageTaskSubmissions).Returns(DbSetMockHelper.CreateDbSetMock(_submissions));
        _db.Setup(d => d.AssetReferences).Returns(DbSetMockHelper.CreateDbSetMock(_refs));
        _db.Setup(d => d.Assets).Returns(DbSetMockHelper.CreateDbSetMock(_assets));
        _db.Setup(d => d.Pages).Returns(DbSetMockHelper.CreateDbSetMock(new List<Page> { _page }));
        _db.Setup(d => d.Panels).Returns(DbSetMockHelper.CreateDbSetMock(_panels));
    }

    private Guid Art(Panel? panel = null, int version = 1, Guid? page = null, Guid? stage = null, byte[]? bytes = null)
    {
        var asset = Asset.Create(Guid.NewGuid(), new string('a', 64), bytes?.Length ?? 1, "image/png");
        _assets.Add(asset);
        if (bytes != null)
            _storage.Setup(s => s.OpenReadAsync(asset.StorageKey, default)).ReturnsAsync(() => new MemoryStream(bytes));
        var art = AssetReference.Create(asset.Id, asset.WorkspaceId, _page.ChapterId, page ?? _page.Id,
            stage ?? _prior.Id, version, null, "art.png", Guid.NewGuid(), panel?.Id);
        _refs.Add(art);
        return art.Id;
    }

    private StageTask Submit(Guid[] ids, bool chapter = false, bool approved = true, bool link = true)
    {
        var cell = StageTask.Create(Guid.NewGuid(), _page.ChapterId, _prior.Id, chapter ? null : _page.Id);
        _cells.Add(cell);
        cell.AssignTo(Guid.NewGuid());
        cell.Start(true);
        var submission = StageTaskSubmission.Create(cell.Id, _page.ChapterId, Guid.NewGuid(), 1, ids, approved);
        _submissions.Add(submission);
        cell.Submit(link ? submission.Id : null, false);
        return cell;
    }

    private Task<ApprovedPriorPageInput> Resolve() => AiImageDraftRules.ResolveApprovedPriorPageInputAsync(
        _db.Object, _page.ChapterId, _page.Id, _target.Id, default);

    private Task<AssetReference?> ForPanel(Panel panel) => AiImageDraftRules.ApprovedPriorInputAsync(
        _db.Object, _page.ChapterId, _page.Id, panel.Id, _target.Id, default);

    private Task<ExportPageImage> Build(ApprovedPriorPageInput input) => AiImageDraftRules.BuildApprovedPriorPageInputAsync(
        _db.Object, _storage.Object, new SkiaPageLetteringCompositor(), _page.Id, input, default);

    [Theory]
    [InlineData("A", WorkspaceRole.Letterer, true)]
    [InlineData(null, WorkspaceRole.Letterer, true)]
    [InlineData(null, WorkspaceRole.Artist, false)]
    [InlineData("C", WorkspaceRole.Letterer, false)]
    public async Task Parallel_tracks_require_one_direct_artist(string? track, WorkspaceRole role, bool valid)
    {
        _prior.SetTrack("A");
        var other = PipelineStage.Create(_prior.PipelineDefinitionId, "Letter", "letter", 2, allowedRole: role);
        other.SetTrack("B");
        _stages.Add(other);
        _target.SetTrack(track);
        var id = Art();
        Submit([id]);
        var result = await Resolve();
        if (valid) result.ReferenceId.Should().Be(id);
        else result.Reason.Should().Contain("Artist");
    }

    [Theory]
    [InlineData("reopened")]
    [InlineData("outdated")]
    [InlineData("pending")]
    [InlineData("unlinked")]
    [InlineData("ambiguous")]
    public async Task Invalid_approval_never_falls_back_to_older_artwork(string state)
    {
        var panel = Panel.Create(_page.Id, 1, 1);
        _panels.Add(panel);
        Submit([Art()], chapter: true);
        var cell = Submit(state == "ambiguous" ? [Art(), Art(version: 2)] : [Art()],
            approved: state != "pending", link: state != "unlinked");
        if (state == "reopened") cell.Reopen();
        if (state == "outdated") cell.MarkInputOutdated("Đổi bố cục");
        var result = await Resolve();
        result.Reason.Should().StartWith("Không xác định được bản đã duyệt của bước trước");
        result.SourceReferenceIds.Should().BeEmpty();
        result.ReferenceId.Should().BeNull();
        (await ForPanel(panel)).Should().BeNull();
    }

    [Fact]
    public async Task Chapter_submission_prefers_whole_page_and_ignores_unsubmitted_or_unrelated_art()
    {
        var panel = Panel.Create(_page.Id, 1, 1);
        _panels.Add(panel);
        var whole = Art(bytes: [1, 2, 3]);
        var cell = Submit([Art(panel), whole, Art(page: Guid.NewGuid()), Art(stage: _target.Id)], chapter: true);
        _submissions.Add(StageTaskSubmission.Create(cell.Id, _page.ChapterId, Guid.NewGuid(), 2, [Art(version: 2)], true));
        Art(version: 3);
        var result = await Resolve();
        result.ReferenceId.Should().Be(whole);
        result.SourceReferenceIds.Should().Equal(whole);
        (await ForPanel(panel))!.Id.Should().Be(whole);
        (await Build(result)).Content.Should().Equal(new byte[] { 1, 2, 3 });
    }

    [Fact]
    public async Task Partial_page_only_works_for_the_submitted_live_panel()
    {
        var one = Panel.Create(_page.Id, 1, 1);
        var two = Panel.Create(_page.Id, 2, 2);
        _panels.AddRange([one, two]);
        var id = Art(one);
        Submit([id]);
        (await Resolve()).Reason.Should().Contain("panel");
        (await ForPanel(one))!.Id.Should().Be(id);
        (await ForPanel(two)).Should().BeNull();
        one.IsDeleted = true;
        (await ForPanel(one)).Should().BeNull();
    }

    private static byte[] Solid(SKColor color)
    {
        using var bmp = new SKBitmap(32, 32);
        bmp.Erase(color);
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public async Task Pencil_panels_use_reading_order_and_compose_in_their_boxes()
    {
        var left = Panel.Create(_page.Id, 1, 2, """{"x":0,"y":0,"width":600,"height":600}""");
        var right = Panel.Create(_page.Id, 2, 1, """{"x":600,"y":0,"width":600,"height":600}""");
        var deleted = Panel.Create(_page.Id, 3, 3);
        deleted.IsDeleted = true;
        _panels.AddRange([left, right, deleted]);
        var red = Art(left, 2, bytes: Solid(SKColors.Red));
        var blue = Art(right, bytes: Solid(SKColors.Blue));
        Submit([Art(left), red, blue, Art(deleted)]);
        Art(left, 3);
        var input = await Resolve();
        input.ReferenceId.Should().BeNull();
        input.Reason.Should().BeNull();
        input.SourceReferenceIds.Should().Equal(blue, red);
        (await ForPanel(left))!.Id.Should().Be(red);
        var page = await Build(input);
        page.PageNumber.Should().Be(3);
        using var bitmap = SKBitmap.Decode(page.Content);
        bitmap.GetPixel(300, 300).Should().Be(SKColors.Red);
        bitmap.GetPixel(900, 300).Should().Be(SKColors.Blue);
    }

    [Fact]
    public async Task Worker_rejects_missing_files_empty_files_and_changed_layout()
    {
        var panel = Panel.Create(_page.Id, 1, 1);
        _panels.Add(panel);
        Submit([Art(panel)]);
        var input = await Resolve();
        Func<Task> build = () => Build(input);
        await build.Should().ThrowAsync<FileNotFoundException>();
        _storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), default)).ReturnsAsync(() => new MemoryStream());
        await build.Should().ThrowAsync<InvalidDataException>();
        _panels.Clear();
        await build.Should().ThrowAsync<InvalidOperationException>();
        var invalid = await Resolve();
        invalid.SourceReferenceIds.Should().BeEmpty();
        Func<Task> invalidBuild = () => Build(invalid);
        await invalidBuild.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Page_freshness_compares_the_current_approval_and_skips_bible_drafts()
    {
        var id = Art();
        var cell = Submit([id]);
        AiImageDraft PageDraft(Guid? inputId)
        {
            var draft = AiImageDraft.Create(Guid.NewGuid(), Guid.NewGuid(), _page.ChapterId, _page.Id, Guid.NewGuid(),
                _target.Id, AiImageTool.LineArt, AiImageDraftPurpose.Draft, false, Guid.NewGuid(), null,
                "prompt", "tpl", "[]", "[]", inputId, null, "p", "m", contentFingerprint: "old");
            // Mô phỏng dữ liệu nháp trang trước khi có factory trong Domain.
            typeof(AiImageDraft).GetProperty(nameof(AiImageDraft.PanelId))!.SetValue(draft, null);
            return draft;
        }

        var current = PageDraft(id);
        var other = PageDraft(Art(version: 2));
        var noInput = PageDraft(null);
        var bible = AiImageDraft.CreateForBibleEntry(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), null, "prompt", "tpl", "[]", "[]", null, "p", "m");
        var result = await AiImageDraftRules.FreshnessAsync(_db.Object, [current, other, noInput, bible], default);
        result.Should().NotContainKey(bible.Id);
        result[current.Id].InputIsCurrent.Should().BeTrue();
        result[current.Id].InputStageName.Should().Be(_prior.Name);
        result[current.Id].ContentChanged.Should().BeNull();
        result[other.Id].InputIsCurrent.Should().BeFalse();
        result[noInput.Id].InputIsCurrent.Should().BeNull();

        cell.Reopen();
        var reopened = await AiImageDraftRules.FreshnessAsync(_db.Object, [current], default);
        reopened[current.Id].InputIsCurrent.Should().BeFalse();
    }
}
