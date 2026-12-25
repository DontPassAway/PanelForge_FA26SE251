using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Commands.ReopenChapter;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.PreviewLinks.Commands;
using PanelForge.Application.Features.PreviewLinks.Common;
using PanelForge.Application.Features.PreviewLinks.Models;
using PanelForge.Application.Features.PreviewLinks.Queries;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Preview;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.PreviewLinks;

/// <summary>CF5 UC-11 / UC-21 / UC-24: link xem thử theo email, có hạn, thu hồi được, ghi log mọi lần truy cập (BR-09, BR-17).</summary>
public class PreviewLinkTests
{
    /// <summary>Signer giả: token = "assetRefId|linkId".</summary>
    private sealed class FakeSigner : IAssetLinkSigner
    {
        public string Create(Guid assetReferenceId, Guid userId, TimeSpan lifetime) => $"{assetReferenceId}|{userId}";

        public AssetLinkClaims? Validate(string token)
        {
            var parts = token.Split('|');
            return parts.Length == 2 && Guid.TryParse(parts[0], out var a) && Guid.TryParse(parts[1], out var u)
                ? new AssetLinkClaims(a, u) : null;
        }
    }

    private sealed class Fixture
    {
        public readonly PanelForgeDbContext Db = InMemoryDb.Create();
        public readonly FakeSigner Signer = new();
        public readonly Guid ProducerId = Guid.NewGuid();
        public readonly Chapter Chapter;
        public readonly Page Page1;
        public readonly Page Page2;
        public readonly Panel Panel1;
        public readonly AssetReference InkV1;
        public readonly AssetReference InkV2;
        public readonly AssetReference Pencil;

        public Fixture(bool approve = true)
        {
            var studio = StudioWorkspace.Create("Studio", ProducerId);
            Db.StudioWorkspaces.Add(studio);
            Db.WorkspaceMembers.Add(WorkspaceMember.Create(studio.Id, ProducerId, WorkspaceRole.Producer));
            var series = DomainSeries.Create(studio.Id, "Lantern", ReadingDirection.RightToLeft);
            Db.Series.Add(series);
            Chapter = Chapter.Create(series.Id, 1, "Lá thư").InProduction();
            if (approve) Chapter.Approve();
            Db.Chapters.Add(Chapter);
            Page1 = Page.CreateNew(Chapter.Id, 1, default, 1200, 1800, 300);
            Page2 = Page.CreateNew(Chapter.Id, 2, default, 1200, 1800, 300);
            Db.Pages.AddRange(Page1, Page2);
            Panel1 = Panel.Create(Page1.Id, 1, 1);
            Db.Panels.Add(Panel1);

            var def = PipelineDefinition.Create(studio.Id, "P", seriesId: series.Id);
            Db.PipelineDefinitions.Add(def);
            var pencil = PipelineStage.Create(def.Id, "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isInitial: true);
            var ink = PipelineStage.Create(def.Id, "Ink", "ink", 2, allowedRole: WorkspaceRole.Artist);
            Db.PipelineStages.AddRange(pencil, ink);

            AssetReference Ref(Page p, PipelineStage s, int v) =>
                AssetReference.Create(Guid.NewGuid(), studio.Id, Chapter.Id, p.Id, s.Id, v, null, $"p{p.PageNumber}v{v}.png", ProducerId);
            Pencil = Ref(Page1, pencil, 1);
            InkV1 = Ref(Page1, ink, 1);
            InkV2 = Ref(Page1, ink, 2);
            Db.AssetReferences.AddRange(Pencil, InkV1, InkV2, Ref(Page2, pencil, 1));
            Db.SaveChanges();
        }

        public async Task<(Guid Id, string Token)> CreateLink(int? hours = null, string? language = null)
        {
            var r = await new CreatePreviewLinkCommandHandler(Db).Handle(
                new CreatePreviewLinkCommand(Chapter.Id, ProducerId, "Editor@Publisher.com", hours, language), default);
            r.IsSuccess.Should().BeTrue(r.ErrorMessage);
            return (r.Value!.Id, r.Value.Token);
        }

        public Task<Result<PanelForge.Application.Features.PreviewLinks.Models.PreviewChapterDto>> Open(string? token) =>
            new OpenPreviewCommandHandler(Db, Signer).Handle(new OpenPreviewCommand(token, "1.2.3.4"), default);
    }

    [Fact]
    public async Task Create_OnlyForApprovedChapter_StoresHashNotToken_AndSnapshotsFinalStageLatestVersion()
    {
        var notApproved = new Fixture(approve: false);
        (await new CreatePreviewLinkCommandHandler(notApproved.Db).Handle(
                new CreatePreviewLinkCommand(notApproved.Chapter.Id, notApproved.ProducerId, "a@b.com", null), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        var f = new Fixture();
        var (id, token) = await f.CreateLink();

        var link = f.Db.PreviewLinks.Single(l => l.Id == id);
        link.RecipientEmail.Should().Be("editor@publisher.com");
        link.TokenHash.Should().Be(PreviewLinkRules.Hash(token)).And.NotBe(token);
        link.ExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddHours(PreviewLinkRules.DefaultHours), TimeSpan.FromMinutes(1));
        // Trang 1: Ink v2 (stage cuối, mới nhất); trang 2: chỉ có Pencil
        link.SnapshotArtworkIds.Should().HaveCount(2).And.Contain(f.InkV2.Id).And.NotContain(f.InkV1.Id);
    }

    [Fact]
    public async Task Create_GridCell_UsesLatestApprovedSubmission_NotRejectedOrNewerUpload()
    {
        var f = new Fixture();
        var cell = StageTask.Create(f.Chapter.SeriesId, f.Chapter.Id, f.InkV1.PipelineStageId, f.Page1.Id);
        f.Db.StageTasks.Add(cell);
        var approved = StageTaskSubmission.Create(cell.Id, f.Chapter.Id, f.ProducerId, 1, [f.InkV1.Id], autoApproved: false);
        approved.Approve(f.ProducerId);
        var rejected = StageTaskSubmission.Create(cell.Id, f.Chapter.Id, f.ProducerId, 2, [f.InkV2.Id], autoApproved: false);
        rejected.Reject(f.ProducerId, "Sai màu");
        f.Db.StageTaskSubmissions.AddRange(approved, rejected);
        f.Db.SaveChanges();

        var (id, _) = await f.CreateLink();

        // BR-06/BR-20: InkV2 bị trả về nên bản cuối của trang 1 là InkV1 (lần nộp đã duyệt), không phải bản upload mới nhất
        f.Db.PreviewLinks.Single(l => l.Id == id).SnapshotArtworkIds.Should().Contain(f.InkV1.Id).And.NotContain(f.InkV2.Id);
    }

    [Fact]
    public async Task Create_GridCellWithOnlyRejectedSubmission_FallsBackToLowerStage()
    {
        var f = new Fixture();
        var cell = StageTask.Create(f.Chapter.SeriesId, f.Chapter.Id, f.InkV1.PipelineStageId, f.Page1.Id);
        f.Db.StageTasks.Add(cell);
        var rejected = StageTaskSubmission.Create(cell.Id, f.Chapter.Id, f.ProducerId, 1, [f.InkV1.Id, f.InkV2.Id], autoApproved: false);
        rejected.Reject(f.ProducerId, "Làm lại");
        f.Db.StageTaskSubmissions.Add(rejected);
        f.Db.SaveChanges();

        var (id, _) = await f.CreateLink();

        f.Db.PreviewLinks.Single(l => l.Id == id).SnapshotArtworkIds.Should().Contain(f.Pencil.Id)
            .And.NotContain(f.InkV1.Id).And.NotContain(f.InkV2.Id);
    }

    [Theory]
    [InlineData("khong-phai-email", null)]
    [InlineData("a@b.com", 0)]
    [InlineData("a@b.com", 73)]
    public async Task Create_InvalidEmailOrDuration_IsValidation(string email, int? hours)
    {
        var f = new Fixture();
        var r = await new CreatePreviewLinkCommandHandler(f.Db).Handle(
            new CreatePreviewLinkCommand(f.Chapter.Id, f.ProducerId, email, hours), default);
        r.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task Open_ValidToken_ReturnsSnapshotWithWatermark_AndLogsAccess()
    {
        var f = new Fixture();
        var (id, token) = await f.CreateLink();

        var r = await f.Open(token);

        r.IsSuccess.Should().BeTrue();
        r.Value!.WatermarkText.Should().Contain("editor@publisher.com");
        r.Value.ReadingDirection.Should().Be(ReadingDirection.RightToLeft);
        r.Value.Pages.Select(p => p.PageNumber).Should().Equal(1, 2);
        r.Value.Pages[0].AssetReferenceId.Should().Be(f.InkV2.Id);
        r.Value.Pages[0].Panels.Should().ContainSingle(p => p.PanelId == f.Panel1.Id);
        r.Value.Pages[0].ImageUrl.Should().StartWith("/api/preview/images?token=");
        f.Db.PreviewLinkAccessLogs.Should().ContainSingle(l => l.PreviewLinkId == id && l.Allowed && l.Action == "Open");
    }

    [Fact]
    public async Task Open_InvalidRevokedOrExpired_IsForbidden_AndEveryAttemptIsLogged()
    {
        var f = new Fixture();
        var (id, token) = await f.CreateLink();

        (await f.Open("sai-token")).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        var link = f.Db.PreviewLinks.Single(l => l.Id == id);
        typeof(PreviewLink).GetProperty(nameof(PreviewLink.ExpiresAt))!.SetValue(link, DateTime.UtcNow.AddMinutes(-1));
        await f.Db.SaveChangesAsync();
        (await f.Open(token)).ErrorMessage.Should().Contain("hết hạn");

        typeof(PreviewLink).GetProperty(nameof(PreviewLink.ExpiresAt))!.SetValue(link, DateTime.UtcNow.AddHours(1));
        await f.Db.SaveChangesAsync();
        await new RevokePreviewLinkCommandHandler(f.Db).Handle(new RevokePreviewLinkCommand(f.Chapter.Id, id, f.ProducerId), default);
        (await f.Open(token)).ErrorMessage.Should().Contain("thu hồi");

        f.Db.PreviewLinkAccessLogs.Select(l => l.DenyReason).Should().BeEquivalentTo(new[] { "InvalidToken", "Expired", "Revoked" });
        f.Db.PreviewLinkAccessLogs.Should().OnlyContain(l => !l.Allowed);
    }

    [Fact]
    public async Task Image_OutsideSnapshotOrAfterRevoke_IsForbidden()
    {
        var f = new Fixture();
        var (id, _) = await f.CreateLink();
        var images = new GetPreviewImageQueryHandler(f.Db, f.Signer, new Moq.Mock<IAssetStorage>().Object,
            new Moq.Mock<PanelForge.Application.Common.Interfaces.Persistence.IPageRepository>().Object,
            new Moq.Mock<IPageLetteringCompositor>().Object);

        // Ink v1 không thuộc snapshot (snapshot là v2)
        (await images.Handle(new GetPreviewImageQuery(f.Signer.Create(f.InkV1.Id, id, TimeSpan.Zero), null), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        await new RevokePreviewLinkCommandHandler(f.Db).Handle(new RevokePreviewLinkCommand(f.Chapter.Id, id, f.ProducerId), default);
        (await images.Handle(new GetPreviewImageQuery(f.Signer.Create(f.InkV2.Id, id, TimeSpan.Zero), null), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        f.Db.PreviewLinkAccessLogs.Select(l => l.DenyReason).Should().BeEquivalentTo(new[] { "NotInSnapshot", "Revoked" });
    }

    [Fact]
    public async Task Feedback_IsBoundToTheViewedVersion_AndValidatesPageAndPanel()
    {
        var f = new Fixture();
        var (id, token) = await f.CreateLink();
        var handler = new SubmitPreviewFeedbackCommandHandler(f.Db);

        (await handler.Handle(new SubmitPreviewFeedbackCommand(token, "x", Guid.NewGuid(), null, null), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new SubmitPreviewFeedbackCommand(token, "x", f.Page2.Id, f.Panel1.Id, null), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new SubmitPreviewFeedbackCommand(token, "  ", null, null, null), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);

        var ok = await handler.Handle(new SubmitPreviewFeedbackCommand(token, "Khung 1 tối quá", f.Page1.Id, f.Panel1.Id, null), default);

        ok.IsSuccess.Should().BeTrue();
        ok.Value!.AssetReferenceId.Should().Be(f.InkV2.Id);
        ok.Value.PreviewLinkId.Should().Be(id);
        ok.Value.RecipientEmail.Should().Be("editor@publisher.com");
        ok.Value.Status.Should().Be(PreviewFeedbackStatus.New);
        // Số chiếu sẵn cho FE: trang 1, khung 1, artwork v2 (1-based), không nhầm với ChapterVersion (VersionVector)
        (ok.Value.PageNumber, ok.Value.PanelNumber, ok.Value.ArtworkVersionNumber).Should().Be((1, f.Panel1.PanelNumber, 2));

        var listed = await new GetPreviewFeedbackQueryHandler(f.Db).Handle(new GetPreviewFeedbackQuery(f.Chapter.Id, null), default);
        listed.Value!.Should().ContainSingle().Which.ArtworkVersionNumber.Should().Be(2);
    }

    [Fact]
    public async Task Feedback_StoresOptionalReviewerName_AndRejectsTooLongName()
    {
        var f = new Fixture();
        var (_, token) = await f.CreateLink();
        var handler = new SubmitPreviewFeedbackCommandHandler(f.Db);

        var named = await handler.Handle(
            new SubmitPreviewFeedbackCommand(token, "Thoại ổn", null, null, null, "  Cố vấn Minh "), default);
        named.Value!.ReviewerName.Should().Be("Cố vấn Minh");
        named.Value.Message.Should().Be("Thoại ổn");

        (await handler.Handle(new SubmitPreviewFeedbackCommand(token, "x", null, null, null, "   "), default))
            .Value!.ReviewerName.Should().BeNull();
        (await handler.Handle(new SubmitPreviewFeedbackCommand(token, "x", null, null, null, new string('a', 81)), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task Triage_NeedsChangeRequiresNote()
    {
        var f = new Fixture();
        var (_, token) = await f.CreateLink();
        var fb = (await new SubmitPreviewFeedbackCommandHandler(f.Db).Handle(
            new SubmitPreviewFeedbackCommand(token, "Sai chính tả trang 2", f.Page2.Id, null, null), default)).Value!;
        var triage = new TriagePreviewFeedbackCommandHandler(f.Db);

        (await triage.Handle(new TriagePreviewFeedbackCommand(f.Chapter.Id, fb.Id, f.ProducerId, PreviewFeedbackStatus.NeedsChange, " "), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        var ok = await triage.Handle(new TriagePreviewFeedbackCommand(
            f.Chapter.Id, fb.Id, f.ProducerId, PreviewFeedbackStatus.NeedsChange, "Sửa thoại trang 2"), default);
        ok.Value!.Status.Should().Be(PreviewFeedbackStatus.NeedsChange);
    }

    [Fact]
    public async Task ReopenChapter_RevokesActiveLinks_AndListShowsStatusAndCounts()
    {
        var f = new Fixture();
        var (id, token) = await f.CreateLink();
        await f.Open(token);
        await f.Open("sai");

        var reopened = await new ReopenChapterCommandHandler(f.Db).Handle(
            new ReopenChapterCommand(f.Chapter.Id, f.ProducerId, "Cần sửa theo phản hồi"), default);
        reopened.IsSuccess.Should().BeTrue(reopened.ErrorMessage);

        var list = (await new GetPreviewLinksQueryHandler(f.Db).Handle(new GetPreviewLinksQuery(f.Chapter.Id), default)).Value!;
        var dto = list.Single(l => l.Id == id);
        dto.Status.Should().Be("Revoked");
        dto.RevokeReason.Should().Be("Chương được mở lại");
        dto.AccessCount.Should().Be(1);
        (await f.Open(token)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    // ── BR-34 / REL-08: xem thử ấn bản dịch ──

    /// <summary>Ấn bản en đã nghiệm thu, ghim canvas version 5 của trang 1 với lớp chữ tiếng Anh.</summary>
    private static async Task<(ChapterEdition Edition, Guid SnapshotId, Mock<IPageRepository> Pages)> ApprovedEnglishEdition(Fixture f)
    {
        f.Page1.AddElement("SPEECH_BALLOON", 100, 120, 300, 200, 2, f.ProducerId, "Đi thôi!");
        f.Page1.BranchTranslationLayer("en", f.ProducerId);
        var balloon = f.Page1.ActiveTranslationLayer("en").Single();
        f.Page1.UpsertTranslationElement("en", balloon.ElementId, balloon.ElementType, balloon.X, balloon.Y, balloon.Width,
            balloon.Height, balloon.Rotation, balloon.ZIndex, "Let's go!", balloon.Style, null, f.ProducerId);
        var pages = new Mock<IPageRepository>();
        pages.Setup(r => r.GetStreamVersionAsync(f.Page1.Id, It.IsAny<CancellationToken>())).ReturnsAsync(5);
        pages.Setup(r => r.GetAtVersionAsync(f.Page1.Id, 5, It.IsAny<CancellationToken>())).ReturnsAsync(f.Page1);
        var snapshot = await ChapterSnapshotBuilder.CreateAsync(f.Db, pages.Object, f.Chapter, f.ProducerId, default, "en");
        f.Db.ChapterSnapshots.Add(snapshot);
        var edition = ChapterEdition.Create(f.Chapter.Id, "en");
        edition.Approve(snapshot.Id, f.ProducerId);
        f.Db.ChapterEditions.Add(edition);
        await f.Db.SaveChangesAsync();
        return (edition, snapshot.Id, pages);
    }

    [Fact]
    public async Task TranslatedEdition_LinkShowsItsSnapshot_WithTranslatedLettering()
    {
        var f = new Fixture();
        var asset = Asset.Create(f.Chapter.Id, new string('a', 64), 1, "image/png");
        var art = AssetReference.Create(asset.Id, Guid.NewGuid(), f.Chapter.Id, f.Page1.Id, f.InkV2.PipelineStageId, 3, null, "p1v3.png", f.ProducerId);
        f.Db.Assets.Add(asset);
        f.Db.AssetReferences.Add(art);
        await f.Db.SaveChangesAsync();
        var (_, snapshotId, pages) = await ApprovedEnglishEdition(f);

        var (id, token) = await f.CreateLink(language: "en");

        var link = f.Db.PreviewLinks.Single(l => l.Id == id);
        link.ChapterSnapshotId.Should().Be(snapshotId);
        link.SnapshotArtworkIds.Should().Contain(art.Id);
        (await f.Open(token)).Value!.LanguageCode.Should().Be("en");
        (await new GetPreviewLinksQueryHandler(f.Db).Handle(new GetPreviewLinksQuery(f.Chapter.Id), default))
            .Value!.Single().LanguageCode.Should().Be("en");

        var storage = new Mock<IAssetStorage>();
        storage.Setup(s => s.OpenReadAsync(asset.StorageKey, It.IsAny<CancellationToken>())).ReturnsAsync(() => new MemoryStream([7]));
        IReadOnlyList<ExportLetteringElement>? drawn = null;
        var compositor = new Mock<IPageLetteringCompositor>();
        compositor.Setup(c => c.Compose(It.IsAny<ExportPageImage>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<IReadOnlyList<ExportLetteringElement>>()))
            .Callback((ExportPageImage _, int _, int _, IReadOnlyList<ExportLetteringElement> e) => drawn = e)
            .Returns((ExportPageImage image, int _, int _, IReadOnlyList<ExportLetteringElement> _) => image);
        var image = await new GetPreviewImageQueryHandler(f.Db, f.Signer, storage.Object, pages.Object, compositor.Object)
            .Handle(new GetPreviewImageQuery(f.Signer.Create(art.Id, id, TimeSpan.Zero), null), default);

        image.IsSuccess.Should().BeTrue(image.ErrorMessage);
        drawn.Should().ContainSingle().Which.Text.Should().Be("Let's go!");
        pages.Verify(p => p.GetAsync(f.Page1.Id, It.IsAny<CancellationToken>()), Times.Never); // không đọc canvas đang sửa
    }

    [Fact]
    public async Task TranslatedEdition_UnknownLanguage_MissingOrUnapprovedEdition_IsRejected()
    {
        var f = new Fixture();
        var (edition, _, _) = await ApprovedEnglishEdition(f);
        Task<Result<CreatedPreviewLinkDto>> Create(string language) => new CreatePreviewLinkCommandHandler(f.Db).Handle(
            new CreatePreviewLinkCommand(f.Chapter.Id, f.ProducerId, "a@b.com", null, language), default);

        (await Create("xx")).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await Create("ja")).ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        edition.Reopen();
        await f.Db.SaveChangesAsync();
        (await Create("en")).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        f.Db.PreviewLinks.Should().BeEmpty();
    }

    [Fact]
    public async Task ReopenEdition_RevokesLinksOfThatEditionOnly()
    {
        var f = new Fixture();
        await ApprovedEnglishEdition(f);
        var (original, _) = await f.CreateLink();
        var (english, token) = await f.CreateLink(language: "en");

        (await new ReopenEditionCommandHandler(f.Db).Handle(
            new ReopenEditionCommand(f.Chapter.Id, "en", f.ProducerId, "Sửa bản dịch"), default)).IsSuccess.Should().BeTrue();

        (await f.Open(token)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        f.Db.PreviewLinks.Single(l => l.Id == english).RevokeReason.Should().Be("Ấn bản được mở lại");
        f.Db.PreviewLinks.Single(l => l.Id == original).IsRevoked.Should().BeFalse();
    }

    // ── 5.7 / 3.7: phản hồi "cần sửa" → trả ô lưới về làm lại ──

    /// <summary>Ô lưới (trang × công đoạn) giao qua lô cho một Artist; <paramref name="status"/> Approved hoặc InProgress.</summary>
    private static async Task<(StageTask Cell, Guid Assignee)> GridWork(
        Fixture f, Guid stageId, Page page, StageTaskStatus status = StageTaskStatus.Approved)
    {
        var assignee = Guid.NewGuid();
        var lot = StageTaskLot.Create(f.Chapter.SeriesId, f.Chapter.Id, stageId, assignee, WorkspaceRole.Artist, f.ProducerId,
            $"Việc trang {page.PageNumber}", null);
        var cell = StageTask.Create(f.Chapter.SeriesId, f.Chapter.Id, stageId, page.Id);
        cell.AssignTo(lot.Id, prerequisitesApproved: true);
        cell.Start(prerequisitesApproved: true);
        if (status == StageTaskStatus.Approved) cell.Submit(null, isApprovalGate: false);
        f.Db.AddRange(lot, cell);
        await f.Db.SaveChangesAsync();
        return (cell, assignee);
    }

    /// <summary>Ô Ink trang 1 đã duyệt, phản hồi panel 1 đã triage NeedsChange.</summary>
    private static async Task<(PreviewFeedbackDto Feedback, StageTask Ink, Guid InkAssignee)> NeedsChange(Fixture f)
    {
        var (ink, assignee) = await GridWork(f, f.InkV2.PipelineStageId, f.Page1);

        var (_, token) = await f.CreateLink();
        var fb = (await new SubmitPreviewFeedbackCommandHandler(f.Db).Handle(
            new SubmitPreviewFeedbackCommand(token, "Khung 1 tối quá", f.Page1.Id, f.Panel1.Id, null), default)).Value!;
        await new TriagePreviewFeedbackCommandHandler(f.Db).Handle(new TriagePreviewFeedbackCommand(
            f.Chapter.Id, fb.Id, f.ProducerId, PreviewFeedbackStatus.NeedsChange, "Tăng sáng khung 1"), default);
        return (fb, ink, assignee);
    }

    private static Task<Result<PreviewFeedbackDto>> ToChangeRequest(Fixture f, Guid feedbackId, Guid taskId) =>
        new CreateChangeRequestFromFeedbackCommandHandler(f.Db).Handle(
            new CreateChangeRequestFromFeedbackCommand(f.Chapter.Id, feedbackId, f.ProducerId, taskId, null, null), default);

    private static Task<Result<PanelForge.Application.Features.Chapters.Models.ChapterReviewDto>> Reopen(Fixture f) =>
        new ReopenChapterCommandHandler(f.Db).Handle(new ReopenChapterCommand(f.Chapter.Id, f.ProducerId, "Sửa theo phản hồi"), default);

    [Fact]
    public async Task FeedbackOnEarlierStage_FlagsLaterApprovedStagesOfSamePageForImpactReview_ButNotOtherPages()
    {
        var f = new Fixture();
        var (pencil, _) = await GridWork(f, f.Pencil.PipelineStageId, f.Page1);
        var (otherInk, _) = await GridWork(f, f.InkV2.PipelineStageId, f.Page2);
        var (fb, ink, inkAssignee) = await NeedsChange(f);   // Ink trang 1 đã duyệt
        (await Reopen(f)).IsSuccess.Should().BeTrue();

        var r = await ToChangeRequest(f, fb.Id, pencil.Id);

        r.IsSuccess.Should().BeTrue(r.ErrorMessage);
        pencil.Status.Should().Be(StageTaskStatus.ReworkRequired);
        r.Value!.StageTaskId.Should().Be(pencil.Id);
        // 4.7: Ink cùng trang dựa trên Pencil cũ → không tự làm lại, mà mang cờ lỗi thời chờ Impact Review; duyệt cũ giữ nguyên
        ink.Status.Should().Be(StageTaskStatus.Approved);
        ink.IsInputOutdated.Should().BeTrue();
        ink.OutdatedReason.Should().Contain("Pencil");
        f.Db.Notifications.Should().Contain(n => n.UserId == inkAssignee && n.ChapterId == f.Chapter.Id);
        // Trang khác không bị ảnh hưởng
        otherInk.Status.Should().Be(StageTaskStatus.Approved);
        otherInk.IsInputOutdated.Should().BeFalse();
    }

    [Fact]
    public async Task FeedbackOnEarlierStage_LaterWorkInProgress_KeepsStatus_ButIsNotified()
    {
        var f = new Fixture();
        var (pencil, _) = await GridWork(f, f.Pencil.PipelineStageId, f.Page1);
        var (fb, ink, _) = await NeedsChange(f);
        var (inkInProgress, inkAssignee) = await GridWork(f, f.InkV1.PipelineStageId, f.Page2, StageTaskStatus.InProgress);
        var (pencilPage2, _) = await GridWork(f, f.Pencil.PipelineStageId, f.Page2);
        (await Reopen(f)).IsSuccess.Should().BeTrue();

        (await ToChangeRequest(f, fb.Id, pencilPage2.Id)).IsSuccess.Should().BeTrue();

        inkInProgress.Status.Should().Be(StageTaskStatus.InProgress);
        inkInProgress.IsInputOutdated.Should().BeTrue();
        f.Db.Notifications.Should().Contain(n => n.UserId == inkAssignee && n.ChapterId == f.Chapter.Id);
        ink.IsInputOutdated.Should().BeFalse("Pencil trang 1 không đổi");
    }

    [Fact]
    public async Task FeedbackToChangeRequest_SendsApprovedWorkBack_LinksFeedback_AndBlocksChapterApproval()
    {
        var f = new Fixture();
        var (fb, ink, inkAssignee) = await NeedsChange(f);
        (await Reopen(f)).IsSuccess.Should().BeTrue();

        var r = await ToChangeRequest(f, fb.Id, ink.Id);

        r.IsSuccess.Should().BeTrue(r.ErrorMessage);
        r.Value!.StageTaskId.Should().Be(ink.Id);
        r.Value.ChangeRequestId.Should().BeNull("ô lưới không sinh ChangeRequest");
        f.Db.ChangeRequests.Should().BeEmpty();
        ink.Status.Should().Be(StageTaskStatus.ReworkRequired);
        f.Db.Notifications.Should().Contain(n => n.UserId == inkAssignee && n.Type == NotificationType.AssignmentChangesRequested
                                                 && n.Message.Contains("Khung 1 tối quá") && n.Message.Contains("Tăng sáng khung 1"));

        (await new PanelForge.Application.Features.Chapters.Commands.ApproveChapter.ApproveChapterCommandHandler(
            f.Db, new Moq.Mock<PanelForge.Application.Common.Interfaces.Persistence.IPageRepository>().Object).Handle(
            new PanelForge.Application.Features.Chapters.Commands.ApproveChapter.ApproveChapterCommand(f.Chapter.Id, f.ProducerId), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task FeedbackToChangeRequest_RequiresReopenedChapter_NeedsChangeFeedback_AndTaskOfThisChapter()
    {
        var f = new Fixture();
        var (fb, ink, _) = await NeedsChange(f);
        var (_, token) = await f.CreateLink();
        var fresh = (await new SubmitPreviewFeedbackCommandHandler(f.Db).Handle(
            new SubmitPreviewFeedbackCommand(token, "Hay", null, null, null), default)).Value!;

        (await ToChangeRequest(f, fb.Id, ink.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict); // chương còn Approved
        await Reopen(f);
        (await ToChangeRequest(f, fresh.Id, ink.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict); // chưa triage NeedsChange

        (await ToChangeRequest(f, fb.Id, Guid.NewGuid())).ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        f.Db.ChangeRequests.Should().BeEmpty();
        ink.Status.Should().Be(StageTaskStatus.Approved);
    }

    [Fact]
    public async Task FeedbackToChangeRequest_WorkNotYetApproved_OnlyNotifies_ButWorkUnderReviewIsConflict()
    {
        var f = new Fixture();
        var (fb, _, _) = await NeedsChange(f);
        await Reopen(f);
        var (cell, assignee) = await GridWork(f, f.Pencil.PipelineStageId, f.Page2, StageTaskStatus.InProgress);
        cell.Submit(null, isApprovalGate: true);
        cell.OpenReview(Guid.NewGuid());
        await f.Db.SaveChangesAsync();
        (await ToChangeRequest(f, fb.Id, cell.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        cell.RequestChanges(prerequisitesApproved: true);
        cell.Start(prerequisitesApproved: true);
        await f.Db.SaveChangesAsync();
        var r = await ToChangeRequest(f, fb.Id, cell.Id);

        r.IsSuccess.Should().BeTrue(r.ErrorMessage);
        r.Value!.StageTaskId.Should().Be(cell.Id);
        cell.Status.Should().Be(StageTaskStatus.InProgress);
        f.Db.ChangeRequests.Should().BeEmpty();
        f.Db.Notifications.Should().Contain(n => n.UserId == assignee && n.Type == NotificationType.AssignmentChangesRequested);
    }
}
