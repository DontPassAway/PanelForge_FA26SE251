using FluentAssertions;
using Moq;
using PanelForge.Application.Features.Assignments.Commands.SubmitAssignment;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using Xunit;

namespace PanelForge.UnitTests.Application.Assignments;

/// <summary>CF2 "Điều kiện nộp": Artist chỉ nộp được khi mỗi trang đã có artwork ở stage này.</summary>
public partial class AssignmentTests
{
    [Fact]
    public async Task Submit_ArtistWithoutUploadedArtwork_IsBlocked_ThenWorksAfterUpload()
    {
        var f = new Fixture();
        f.AddPanel(f.Page, 1);
        var a = f.SeedFor(WorkflowEntityType.Page, f.Page.Id);
        await Start(f, a, f.ArtistId);

        var blocked = await SubmitWithoutArtwork(f, a);

        blocked.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        blocked.ErrorMessage.Should().Contain("artwork");
        a.Status.Should().Be(AssignmentStatus.InProgress);
        f.Submissions.Should().BeEmpty();

        f.UploadArtworkFor(a);
        (await SubmitWithoutArtwork(f, a)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Submit_ArtworkOfAnotherStage_DoesNotCount()
    {
        var f = new Fixture();
        f.AddPanel(f.Page, 1);
        var pencil = f.SeedFor(WorkflowEntityType.Page, f.Page.Id);
        await Start(f, pencil, f.ArtistId);
        var ink = f.SeedFor(WorkflowEntityType.Page, f.Page.Id, f.InkStage);
        f.UploadArtworkFor(ink); // artwork ở stage Ink, không phải Pencil

        var result = await SubmitWithoutArtwork(f, pencil);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Submit_ArtworkOfAnotherPage_DoesNotCount()
    {
        var f = new Fixture();
        var second = f.AddPage(2);
        f.AddPanel(f.Page, 1);
        f.AddPanel(second, 1);
        var a = f.SeedFor(WorkflowEntityType.Page, f.Page.Id);
        await Start(f, a, f.ArtistId);

        // Artwork chỉ có ở trang khác thì việc của trang 1 vẫn thiếu
        f.AssetReferences.Add(Fixture_Reference(f, second.Id, a.PipelineStageId));
        (await SubmitWithoutArtwork(f, a)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        f.AssetReferences.Add(Fixture_Reference(f, f.Page.Id, a.PipelineStageId));
        (await SubmitWithoutArtwork(f, a)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Resubmit_AfterRejection_NeedsANewerArtworkVersion()
    {
        var f = new Fixture();
        var (a, cr) = await Returned(f);
        await Start(f, a, f.ArtistId);
        await ResolveCr(f, cr, f.ArtistId);

        // Bản artwork cũ (trước lần bị trả về) không đủ để nộp lại
        foreach (var r in f.AssetReferences) r.CreatedAt = f.Submissions.First().DecidedAt!.Value.AddSeconds(-5);
        var blocked = await SubmitWithoutArtwork(f, a);
        blocked.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        blocked.ErrorMessage.Should().Contain("bản tải lên mới");

        f.UploadArtworkFor(a); // phiên bản mới sau lần từ chối
        (await SubmitWithoutArtwork(f, a)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Submit_ChapterLevelAssignment_DoesNotNeedArtwork()
    {
        var f = new Fixture();
        var script = f.SeedFor(WorkflowEntityType.Chapter, f.Chapter.Id, role: WorkspaceRole.Writer);
        var scene = PanelForge.Domain.Entities.Content.Scene.Create(f.Chapter.Id, 1);
        f.Scenes.Add(scene);
        f.Lines.Add(PanelForge.Domain.Entities.Content.ScriptLine.Create(scene.Id, 1, "Xin chào"));
        await Start(f, script, f.ArtistId);

        (await SubmitWithoutArtwork(f, script)).IsSuccess.Should().BeTrue();
        f.Submissions.Single().ArtworkReferenceIds.Should().BeEmpty();
        f.Submissions.Single().ChapterVersion.Should().Be(f.Chapter.VersionVector);
    }

    [Fact]
    public async Task Submit_RecordsLatestArtworkVersionPerPageAndPanel_OfThisStageOnly()
    {
        var f = new Fixture();
        var panel = f.AddPanel(f.Page, 1);
        var a = f.SeedFor(WorkflowEntityType.Page, f.Page.Id);
        await Start(f, a, f.ArtistId);

        f.AssetReferences.Add(Fixture_Reference(f, f.Page.Id, a.PipelineStageId));            // v1 cả trang
        f.AssetReferences.Add(Fixture_Reference(f, f.Page.Id, a.PipelineStageId));            // v2 cả trang
        f.AssetReferences.Add(Fixture_Reference(f, f.Page.Id, a.PipelineStageId, panel.Id));  // ảnh panel
        f.AssetReferences.Add(Fixture_Reference(f, f.Page.Id, Guid.NewGuid()));               // stage khác: bỏ qua
        (await SubmitWithoutArtwork(f, a)).IsSuccess.Should().BeTrue();

        f.Submissions.Single().ArtworkReferenceIds.Should()
            .BeEquivalentTo(new[] { f.AssetReferences[1].Id, f.AssetReferences[2].Id });
    }

    [Fact]
    public async Task Submit_PanelArtwork_CountsOnlyWhenEveryPanelOfThePageHasOne()
    {
        var f = new Fixture();
        var p1 = f.AddPanel(f.Page, 1);
        var p2 = f.AddPanel(f.Page, 2);
        var a = f.SeedFor(WorkflowEntityType.Page, f.Page.Id);
        await Start(f, a, f.ArtistId);

        f.AssetReferences.Add(Fixture_Reference(f, f.Page.Id, a.PipelineStageId, p1.Id));
        var blocked = await SubmitWithoutArtwork(f, a);
        blocked.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        blocked.ErrorMessage.Should().Contain("mọi Panel");

        f.AssetReferences.Add(Fixture_Reference(f, f.Page.Id, a.PipelineStageId, p2.Id));
        (await SubmitWithoutArtwork(f, a)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Submit_SnapshotsPanelLayout_AndKeepsItAfterPanelsChange()
    {
        var f = new Fixture();
        var p1 = f.AddPanel(f.Page, 1);
        var p2 = f.AddPanel(f.Page, 2);
        p1.UpdateBoundingBox("{\"x\":1}");
        var a = f.SeedFor(WorkflowEntityType.Page, f.Page.Id);
        await Start(f, a, f.ArtistId);
        f.AssetReferences.Add(Fixture_Reference(f, f.Page.Id, a.PipelineStageId, p1.Id));
        f.AssetReferences.Add(Fixture_Reference(f, f.Page.Id, a.PipelineStageId, p2.Id));
        (await SubmitWithoutArtwork(f, a)).IsSuccess.Should().BeTrue();

        // Sau khi nộp: xoá một Panel, đổi toạ độ Panel còn lại. Bố cục của lần nộp không được đổi theo (BR-01).
        f.Panels.Remove(p2);
        p1.UpdateBoundingBox("{\"x\":99}");

        var layout = SubmissionDto.From(f.Submissions.Single()).PanelLayout!;
        layout.Select(l => l.Id).Should().BeEquivalentTo(new[] { p1.Id, p2.Id });
        layout.Single(l => l.Id == p1.Id).BoundingBox.Should().Be("{\"x\":1}");
        layout.Should().OnlyContain(l => l.PageId == f.Page.Id);
    }

    [Fact]
    public async Task Submit_RecordsCanvasStreamVersionOfEachCoveredPage()
    {
        var f = new Fixture();
        var panel = f.AddPanel(f.Page, 1);
        var a = f.SeedFor(WorkflowEntityType.Page, f.Page.Id);
        await Start(f, a, f.ArtistId);
        f.AssetReferences.Add(Fixture_Reference(f, f.Page.Id, a.PipelineStageId, panel.Id));

        var pages = new Mock<PanelForge.Application.Common.Interfaces.Persistence.IPageRepository>();
        pages.Setup(p => p.GetStreamVersionAsync(f.Page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(106);
        (await new SubmitAssignmentCommandHandler(f.Db.Object, pages.Object, Mock.Of<PanelForge.Application.Common.Interfaces.Services.IAssetStorage>(), Mock.Of<PanelForge.Application.Common.Interfaces.Services.IImageThumbnailer>()).Handle(
            new SubmitAssignmentCommand(f.Chapter.Id, a.Id, f.ArtistId), CancellationToken.None)).IsSuccess.Should().BeTrue();

        // Lớp chữ của Letter được duyệt lại đúng tại version này dù sau đó canvas còn đổi (BR-01)
        SubmissionDto.From(f.Submissions.Single()).CanvasVersions.Should()
            .BeEquivalentTo(new Dictionary<Guid, long> { [f.Page.Id] = 106 });
    }

    [Fact]
    public void SubmissionDto_OldSubmissionWithoutCanvasVersions_ReturnsEmpty()
    {
        var old = Submission.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1);
        SubmissionDto.From(old).CanvasVersions.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_IgnoresArtworkOfDeletedPanels()
    {
        var f = new Fixture();
        var old = f.AddPanel(f.Page, 1);
        var a = f.SeedFor(WorkflowEntityType.Page, f.Page.Id);
        await Start(f, a, f.ArtistId);
        f.AssetReferences.Add(Fixture_Reference(f, f.Page.Id, a.PipelineStageId, old.Id));

        // Artist xoá khung cũ rồi dựng khung mới và tải ảnh cho khung mới
        f.Panels.Remove(old);
        var fresh = f.AddPanel(f.Page, 1);
        f.AssetReferences.Add(Fixture_Reference(f, f.Page.Id, a.PipelineStageId, fresh.Id));
        (await SubmitWithoutArtwork(f, a)).IsSuccess.Should().BeTrue();

        var submission = f.Submissions.Single();
        submission.ArtworkReferenceIds.Should().Equal(f.AssetReferences[1].Id);
        SubmissionDto.From(submission).PanelLayout!.Select(l => l.Id).Should().Equal(fresh.Id);
    }

    private static PanelForge.Domain.Entities.Assets.AssetReference Fixture_Reference(
        Fixture f, Guid pageId, Guid stageId, Guid? panelId = null) =>
        PanelForge.Domain.Entities.Assets.AssetReference.Create(
            Guid.NewGuid(), f.Series.WorkspaceId, f.Chapter.Id, pageId, stageId,
            f.AssetReferences.Count + 1, null, "art.png", f.ArtistId, panelId);
}
