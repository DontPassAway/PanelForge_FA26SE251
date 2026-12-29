using PanelForge.Domain.Entities.Identity;
using FluentAssertions;
using PanelForge.Application.Features.Panels.Commands.AssignPanelScriptLines;
using PanelForge.Application.Features.Panels.Commands.UpdatePanelCoordinates;
using PanelForge.Application.Features.CanvasElements.Commands.AddElement;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.SeriesPipeline.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Application.Features.TaskGrid.Commands.UpdateStageTaskLot;
using PanelForge.Application.Features.TaskGrid.Commands.WithdrawStageTask;
using PanelForge.Application.Features.TaskGrid.Commands.ClaimStageTaskReview;
using PanelForge.Application.Features.TaskGrid.Commands.ApproveStageTask;
using PanelForge.Application.Features.TaskGrid.Commands.ConfirmChapterReview;
using PanelForge.Application.Features.TaskGrid.Commands.AssignStageTaskLots;
using PanelForge.Application.Features.TaskGrid.Commands.GenerateStageTasks;
using PanelForge.Application.Features.TaskGrid.Commands.ReopenStageTask;
using PanelForge.Application.Features.TaskGrid.Commands.RequestStageTaskChanges;
using PanelForge.Application.Features.TaskGrid.Commands.ResolveStageTaskImpact;
using PanelForge.Application.Features.TaskGrid.Commands.StartStageTask;
using PanelForge.Application.Features.TaskGrid.Commands.UnassignStageTasks;
using PanelForge.Application.Features.TaskGrid.Commands.RollbackToPencil;
using PanelForge.Application.Features.TaskGrid.Commands.AcknowledgeBalloonCheck;
using PanelForge.Application.Features.TaskGrid.Commands.AcknowledgeAiMarks;
using PanelForge.Application.Features.TaskGrid.Commands.ClearPanelAiMarks;
using PanelForge.Application.Features.TaskGrid.Queries.GetAiBackgroundQuestions;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.TaskGrid.Queries.GetUnreviewedAiMarks;
using PanelForge.Application.Features.TaskGrid.Commands.SubmitStageTasks;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Queries.GetAutoAssignPlan;
using PanelForge.Application.Features.TaskGrid.Queries.GetChapterTaskGrid;
using PanelForge.Application.Features.TaskGrid.Queries.GetStageTaskSubmissions;
using PanelForge.Application.Features.TaskGrid.Queries.GetMyTaskLots;
using PanelForge.Application.Features.TaskGrid.Queries.GetMyWork;
using PanelForge.Application.Features.TaskGrid.Queries.GetTaskGridReviewQueue;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.TaskGrid;

/// <summary>Lưới giao việc V3 – Lát cắt 1: sinh ô, giao lô, start/submit/approve theo BR-19 và BR-06.</summary>
public class TaskGridHandlerTests
{
    private sealed class Fixture
    {
        public readonly Guid ProducerId = Guid.NewGuid();
        public readonly Guid ArtistId = Guid.NewGuid();
        public readonly Guid LettererId = Guid.NewGuid();
        public readonly Guid EditorId = Guid.NewGuid();
        public readonly Guid PendingArtistId = Guid.NewGuid();
        public readonly Chapter Chapter;
        public readonly Series SeriesEntity;
        public readonly PipelineStage Pencil, Ink, Color, Lettering, Review;
        public readonly List<Page> Pages = [];
        public readonly List<Panel> Panels = [];
        public readonly List<ChangeRequest> ChangeRequests = [];
        public readonly List<ScriptLine> ScriptLines = [];
        public readonly List<StageTask> Tasks = [];
        public readonly List<StageTaskLot> Lots = [];
        public readonly List<StageTaskSubmission> Submissions = [];
        public readonly List<Notification> Notifications = [];
        public readonly List<User> Users = [];
        public readonly List<SeriesWorkSlot> SeriesWorkSlots = [];
        public readonly List<AssetReference> Artwork;
        public readonly List<PanelForge.Domain.Entities.Audit.AuditLog> AuditLogs = [];
        public readonly List<AiImageDraft> AiDrafts = [];
        public readonly List<AiImageDraftDownload> AiDraftDownloads = [];
        public readonly List<Asset> Assets = [];
        public readonly Mock<IPanelForgeDbContext> Db = new();
        public readonly Mock<IPageRepository> PageRepo = new();
        public readonly List<ScriptVersion> ScriptVersions = [];
        public Guid WorkspaceId => _workspaceId;
        private readonly Guid _workspaceId;
        private readonly List<WorkspaceMember> _members;

        // Spec D10: Producer ở Studio; vai trò chuyên môn ở Series, thành viên Studio là Member
        public void AddMember(Guid userId, WorkspaceRole role, WorkspaceMemberStatus status = WorkspaceMemberStatus.Active)
        {
            _members.Add(WorkspaceMember.Create(_workspaceId, userId,
                role == WorkspaceRole.Producer ? WorkspaceRole.Producer : WorkspaceRole.Member, status));
            if (WorkTypes.FromRole(role) is not null) SeriesWorkSlots.Add(TestSlot.Of(_seriesId, userId, role));
        }
        public void RemoveMember(Guid userId)
        {
            _members.RemoveAll(m => m.UserId == userId);
            SeriesWorkSlots.RemoveAll(m => m.UserId == userId);
        }
        private readonly Guid _seriesId;
        public Task<Result<AutoAssignPlanDto>> Plan() =>
            new GetAutoAssignPlanQueryHandler(Db.Object).Handle(new GetAutoAssignPlanQuery(Chapter.Id), default);

        public Fixture()
        {
            var workspaceId = Guid.NewGuid();
            var series = Series.Create(workspaceId, "Series", ReadingDirection.RightToLeft);
            SeriesEntity = series;
            Chapter = Chapter.Create(series.Id, 1);
            // ASG-07: lưới chỉ giao việc sau Gate 1
            Chapter.SubmitScript(Guid.NewGuid());
            Chapter.StartProduction(Guid.NewGuid(), null);
            var def = PipelineDefinition.Create(workspaceId, "Pipeline", seriesId: series.Id);

            // Pencil → (A: Ink → Color) ∥ (B: Lettering) → Review (cấp Chương)
            Pencil = PipelineStage.Create(def.Id, "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isInitial: true);
            Ink = PipelineStage.Create(def.Id, "Ink", "ink", 2, allowedRole: WorkspaceRole.Artist);
            Ink.SetTrack("A");
            Color = PipelineStage.Create(def.Id, "Color", "color", 3, allowedRole: WorkspaceRole.Artist, isApprovalGate: true);
            Color.SetTrack("A");
            Lettering = PipelineStage.Create(def.Id, "Lettering", "lettering", 4, allowedRole: WorkspaceRole.Letterer);
            Lettering.SetTrack("B");
            Review = PipelineStage.Create(def.Id, "Review", "review", 5, allowedRole: WorkspaceRole.Editor,
                isApprovalGate: true, isTerminal: true);

            Pages.Add(Page.CreateNew(Chapter.Id, 1, default, 1200, 1800, 300));
            Pages.Add(Page.CreateNew(Chapter.Id, 2, default, 1200, 1800, 300));

            _workspaceId = workspaceId;
            _seriesId = series.Id;
            _members = new List<WorkspaceMember>();
            AddMember(ArtistId, WorkspaceRole.Artist);
            AddMember(LettererId, WorkspaceRole.Letterer);
            AddMember(EditorId, WorkspaceRole.Editor);
            AddMember(PendingArtistId, WorkspaceRole.Artist, WorkspaceMemberStatus.Pending);

            Db.Setup(d => d.Chapters).Returns(DbSetMockHelper.CreateDbSetMock(new List<Chapter> { Chapter }));
            Db.Setup(d => d.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series> { series }));
            Db.Setup(d => d.PipelineDefinitions).Returns(DbSetMockHelper.CreateDbSetMock(new List<PipelineDefinition> { def }));
            Db.Setup(d => d.PipelineStages).Returns(DbSetMockHelper.CreateDbSetMock(
                new List<PipelineStage> { Pencil, Ink, Color, Lettering, Review }));
            Db.Setup(d => d.Pages).Returns(DbSetMockHelper.CreateDbSetMock(Pages));
            Db.Setup(d => d.StageTasks).Returns(DbSetMockHelper.CreateDbSetMock(Tasks));
            Db.Setup(d => d.StageTaskLots).Returns(DbSetMockHelper.CreateDbSetMock(Lots));
            Db.Setup(d => d.StageTaskSubmissions).Returns(DbSetMockHelper.CreateDbSetMock(Submissions));
            Db.Setup(d => d.Notifications).Returns(DbSetMockHelper.CreateDbSetMock(Notifications));
            Db.Setup(d => d.Users).Returns(DbSetMockHelper.CreateDbSetMock(Users));
            // Mỗi trang một panel và ảnh cả trang ở mọi công đoạn, để điều kiện nộp (CF2) của ô cấp Trang được thoả.
            // CreatedAt ở tương lai: vẫn tính là "bản mới" sau lần bị trả về.
            Panels.AddRange(Pages.Select(p => Panel.Create(p.Id, 1, 1, "{\"x\":0,\"y\":0,\"width\":10,\"height\":10}")));
            Artwork = Pages.SelectMany(p => new[] { Pencil, Ink, Color, Lettering, Review }.Select(s =>
            {
                var r = AssetReference.Create(Guid.NewGuid(), workspaceId, Chapter.Id, p.Id, s.Id, 1, null, "art.png", Guid.NewGuid());
                r.CreatedAt = DateTime.UtcNow.AddYears(1);
                return r;
            })).ToList();
            Db.Setup(d => d.Panels).Returns(DbSetMockHelper.CreateDbSetMock(Panels));
            Db.Setup(d => d.ScriptLines).Returns(DbSetMockHelper.CreateDbSetMock(ScriptLines));
            Db.Setup(d => d.AssetReferences).Returns(DbSetMockHelper.CreateDbSetMock(Artwork));
            Db.Setup(d => d.AiImageDrafts).Returns(DbSetMockHelper.CreateDbSetMock(AiDrafts));
            Db.Setup(d => d.AiImageDraftDownloads).Returns(DbSetMockHelper.CreateDbSetMock(AiDraftDownloads));
            Db.Setup(d => d.Assets).Returns(DbSetMockHelper.CreateDbSetMock(Assets));
            Db.Setup(d => d.ChangeRequests).Returns(DbSetMockHelper.CreateDbSetMock(ChangeRequests));
            Db.Setup(d => d.ConsistencyFindings).Returns(DbSetMockHelper.CreateDbSetMock(new List<ConsistencyFinding>()));
            Db.Setup(d => d.AiSuggestions).Returns(DbSetMockHelper.CreateDbSetMock(new List<AiSuggestion>()));
            Db.Setup(d => d.ScriptVersions).Returns(DbSetMockHelper.CreateDbSetMock(ScriptVersions));
            PageRepo.Setup(p => p.GetStreamVersionsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((IReadOnlyCollection<Guid> ids, CancellationToken _) => ids.ToDictionary(id => id, _ => 7L));
            PageRepo.Setup(p => p.GetStreamVersionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(7);
            Db.Setup(d => d.WorkspaceMembers).Returns(DbSetMockHelper.CreateDbSetMock(_members));
            Db.Setup(d => d.SeriesWorkSlots).Returns(DbSetMockHelper.CreateDbSetMock(SeriesWorkSlots));
            Db.Setup(d => d.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
            Db.Setup(d => d.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace>()));
            Db.Setup(d => d.AuditLogs).Returns(DbSetMockHelper.CreateDbSetMock(AuditLogs));
            Db.EnsureWorkSets();
        }

        /// <summary>Sinh ô, chỉ giao Pencil cả 2 trang cho Artist rồi làm xong Pencil (không cổng: nộp là duyệt).</summary>
        public async Task FinishPencilOnly(Action? beforeSubmit = null)
        {
            (await Generate()).IsSuccess.Should().BeTrue();
            (await Assign(false, Lot(Pencil, ArtistId, Cell(Pencil, 0), Cell(Pencil, 1)))).IsSuccess.Should().BeTrue();
            foreach (var i in new[] { 0, 1 }) (await Start(Cell(Pencil, i), ArtistId)).IsSuccess.Should().BeTrue();
            beforeSubmit?.Invoke();
            (await Submit(ArtistId, Cell(Pencil, 0), Cell(Pencil, 1))).IsSuccess.Should().BeTrue();
        }

        public StageTaskLot LotOf(StageTask cell) => Lots.Single(l => l.Id == cell.LotId);

        public Task<Result<IReadOnlyList<StageTaskDto>>> ApproveMany(Guid userId, params StageTask[] tasks) =>
            new PanelForge.Application.Features.TaskGrid.Commands.ApproveStageTasks.ApproveStageTasksCommandHandler(Db.Object, PageRepo.Object)
                .Handle(new(Chapter.Id, tasks.Select(t => t.Id).ToList(), userId, tasks.Select(t => t.CurrentSubmissionId.GetValueOrDefault()).ToList()), default);

        /// <summary>Giao cả 2 trang cho Artist, làm xong Pencil + Ink (không cổng), rồi nộp Color (có cổng) của cả 2 trang.</summary>
        public async Task<StageTask[]> SubmitColorBothPages()
        {
            (await Generate()).IsSuccess.Should().BeTrue();
            (await Assign(false, Lot(Pencil, ArtistId, Cell(Pencil, 0), Cell(Pencil, 1)), Lot(Ink, ArtistId, Cell(Ink, 0), Cell(Ink, 1)),
                Lot(Color, ArtistId, Cell(Color, 0), Cell(Color, 1)))).IsSuccess.Should().BeTrue();
            foreach (var stage in new[] { Pencil, Ink, Color })
            {
                foreach (var i in new[] { 0, 1 }) (await Start(Cell(stage, i), ArtistId)).IsSuccess.Should().BeTrue();
                (await Submit(ArtistId, Cell(stage, 0), Cell(stage, 1))).IsSuccess.Should().BeTrue();
            }
            await SubmitLettering(0, 1);
            return [Cell(Color, 0), Cell(Color, 1)];
        }

        /// <summary>Gate 2 ghép: Letterer nộp Lettering các trang, để ô bước cuối nhánh tranh (Color) duyệt được.</summary>
        public async Task SubmitLettering(params int[] pageIndexes)
        {
            var cells = pageIndexes.Select(i => Cell(Lettering, i)).ToArray();
            var unassigned = cells.Where(c => c.Status == StageTaskStatus.Unassigned).ToArray();
            if (unassigned.Length > 0) (await Assign(false, Lot(Lettering, LettererId, unassigned))).IsSuccess.Should().BeTrue();
            foreach (var c in cells) (await Start(c, LettererId)).IsSuccess.Should().BeTrue();
            (await Submit(LettererId, cells)).IsSuccess.Should().BeTrue();
        }

        public Task<Result<GenerateStageTasksResultDto>> Generate() =>
            new GenerateStageTasksCommandHandler(Db.Object).Handle(new GenerateStageTasksCommand(Chapter.Id, ProducerId), default);

        public Task<Result<AssignStageTaskLotsResultDto>> Assign(bool dryRun, params StageTaskLotRequest[] lots) =>
            new AssignStageTaskLotsCommandHandler(Db.Object).Handle(new AssignStageTaskLotsCommand(Chapter.Id, ProducerId, lots, dryRun), default);

        public Task<Result<StageTaskDto>> Start(StageTask task, Guid userId) =>
            new StartStageTaskCommandHandler(Db.Object).Handle(new StartStageTaskCommand(Chapter.Id, task.Id, userId), default);

        public Task<Result<IReadOnlyList<StageTaskDto>>> Submit(Guid userId, params StageTask[] tasks) =>
            new SubmitStageTasksCommandHandler(Db.Object, PageRepo.Object, Mock.Of<PanelForge.Application.Common.Interfaces.Services.IAssetStorage>(), Mock.Of<PanelForge.Application.Common.Interfaces.Services.IImageThumbnailer>()).Handle(new SubmitStageTasksCommand(Chapter.Id, tasks.Select(t => t.Id).ToList(), userId), default);

        public Task<Result<StageTaskDto>> Approve(StageTask task, Guid userId) =>
            new ApproveStageTaskCommandHandler(Db.Object, PageRepo.Object).Handle(new ApproveStageTaskCommand(Chapter.Id, task.Id, userId, task.CurrentSubmissionId.GetValueOrDefault()), default);

        public StageTask Cell(PipelineStage stage, int pageIndex) =>
            Tasks.Single(t => t.PipelineStageId == stage.Id && t.PageId == Pages[pageIndex].Id);

        public StageTaskLotRequest Lot(PipelineStage stage, Guid assignee, params StageTask[] tasks) =>
            new(stage.Id, assignee, tasks.Select(t => t.Id).ToList(), "brief");

        /// <summary>Sinh ô và giao Trang 1 cho Artist (Pencil, Ink, Color) và Letterer (Lettering).</summary>
        public async Task AssignPageOne()
        {
            (await Generate()).IsSuccess.Should().BeTrue();
            var result = await Assign(false,
                Lot(Pencil, ArtistId, Cell(Pencil, 0)), Lot(Ink, ArtistId, Cell(Ink, 0)),
                Lot(Color, ArtistId, Cell(Color, 0)), Lot(Lettering, LettererId, Cell(Lettering, 0)));
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        }
    }

    // ── Assign Automation Bước 4 (R1) ──

    [Fact]
    public async Task R1_KeepPageOwner_GivesInkToPencilArtist_InOneLot_AndLetteringToLetterer()
    {
        var f = new Fixture();
        f.AddMember(Guid.NewGuid(), WorkspaceRole.Artist);

        await f.FinishPencilOnly();

        var ink = new[] { f.Cell(f.Ink, 0), f.Cell(f.Ink, 1) };
        ink.Should().OnlyContain(c => c.Status == StageTaskStatus.Assigned && c.ReadyAt != null);
        ink.Select(c => c.LotId).Distinct().Should().ContainSingle("trang liền nhau cùng người gom một lô");
        var inkLot = f.LotOf(ink[0]);
        inkLot.AssigneeUserId.Should().Be(f.ArtistId);
        inkLot.IsAutoAssigned.Should().BeTrue();
        inkLot.AutoAssignReason.Should().Contain("Giữ người");

        f.LotOf(f.Cell(f.Lettering, 0)).AssigneeUserId.Should().Be(f.LettererId);
        f.Cell(f.Color, 0).Status.Should().Be(StageTaskStatus.Unassigned, "Ink chưa duyệt");
        f.Notifications.Should().Contain(n => n.Type == NotificationType.AssignmentAssigned && n.UserId == f.ArtistId);
    }

    [Fact]
    public async Task R1_NoLetterer_GivesLetteringToPageArtist_BR31()
    {
        var f = new Fixture();

        await f.FinishPencilOnly(() => f.RemoveMember(f.LettererId));

        var lot = f.LotOf(f.Cell(f.Lettering, 0));
        lot.AssigneeUserId.Should().Be(f.ArtistId);
        lot.AssignedRole.Should().Be(WorkspaceRole.Letterer, "plan 41: lô ghi vai của công đoạn, tức loại việc Lettering");
    }

    [Fact]
    public async Task R1_NobodyActive_LeavesCellsEmpty_AndTellsProducerWhy()
    {
        var f = new Fixture();
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);

        await f.FinishPencilOnly(() => { f.RemoveMember(f.ArtistId); f.RemoveMember(f.LettererId); });

        f.Cell(f.Ink, 0).Status.Should().Be(StageTaskStatus.Unassigned);
        f.Cell(f.Lettering, 0).Status.Should().Be(StageTaskStatus.Unassigned);
        f.Notifications.Should().ContainSingle(n => n.UserId == f.ProducerId && n.Type == NotificationType.AssignmentUpdated)
            .Which.Message.Should().Contain("2 ô Ink để trống").And.Contain("Lettering");
    }

    // ── IMP-2.3: đọc lại trạng thái chương sau khi giữ khoá ──

    [Fact]
    public async Task GridCommands_RecheckChapterAfterLock_WhenApprovedWhileWaiting()
    {
        var f = new Fixture();
        await f.FinishPencilOnly(); // R1 tự giao Ink cho người làm Pencil
        var ink = f.Cell(f.Ink, 0);

        // Lượt duyệt chương chạy xong trong lúc lệnh lưới đứng chờ khoá chương (SELECT ... FOR UPDATE)
        f.Db.Setup(d => d.LockChapterAsync(f.Chapter.Id, It.IsAny<CancellationToken>()))
            .Callback(() => { if (f.Chapter.Status == ChapterStatus.InProduction) f.Chapter.Approve(); })
            .Returns(Task.CompletedTask);

        var start = await f.Start(ink, f.ArtistId);

        start.IsSuccess.Should().BeFalse("chương đã duyệt khi lệnh giữ được khoá (BR-12)");
        start.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        ink.Status.Should().Be(StageTaskStatus.Assigned, "ô không được bắt đầu trên chương đã khoá");
    }

    // ── Assign Automation Bước 2 (R2) và Bước 3 (N3) ──

    [Fact]
    public async Task R2_On_SuggestsLeastLoadedEditorPerCell_NotifiesOnlyThem_AnyEditorCanStillApprove()
    {
        var f = new Fixture();
        var secondEditor = Guid.NewGuid();
        f.AddMember(secondEditor, WorkspaceRole.Editor);

        var color = await f.SubmitColorBothPages();

        color.Should().OnlyContain(c => c.Status == StageTaskStatus.Submitted, "gán mềm, không khoá");
        color.Select(c => c.ReviewerUserId).Should().BeEquivalentTo(new Guid?[] { f.EditorId, secondEditor }, "chia đều theo tải");
        f.Notifications.Where(n => n.Type == NotificationType.AssignmentSubmitted).Select(n => n.UserId)
            .Should().BeEquivalentTo([f.EditorId, secondEditor]);

        // Editor không được gợi ý vẫn duyệt được
        var other = color.First(c => c.ReviewerUserId != f.EditorId);
        (await f.Approve(other, f.EditorId)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ApproveMany_ApprovesAll_GroupsApprovedNotification()
    {
        var f = new Fixture();
        var color = await f.SubmitColorBothPages();

        var result = await f.ApproveMany(f.EditorId, color);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        color.Should().OnlyContain(c => c.Status == StageTaskStatus.Approved);
        f.Submissions.Where(s => color.Select(c => c.Id).Contains(s.StageTaskId) && s.Status == SubmissionStatus.Approved)
            .Should().HaveCount(2);
        f.Notifications.Where(n => n.Type == NotificationType.AssignmentApproved && n.Message!.Contains("Color"))
            .Should().ContainSingle().Which.Message.Should().Be("2 trang Color đã duyệt");
    }

    [Fact]
    public async Task ApproveMany_SelfApprovalOrNotSubmitted_RejectsWholeBatch_ListingPages()
    {
        var f = new Fixture();
        var color = await f.SubmitColorBothPages();

        var self = await f.ApproveMany(f.ArtistId, color);
        self.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        self.ErrorMessage.Should().Contain("Trang 1").And.Contain("Trang 2");

        (await f.Approve(color[1], f.EditorId)).IsSuccess.Should().BeTrue();
        var mixed = await f.ApproveMany(f.EditorId, color);
        mixed.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        mixed.ErrorMessage.Should().Contain("Trang 2");
        color[0].Status.Should().Be(StageTaskStatus.Submitted, "tất cả hoặc không");
    }

    // ── Assign Automation Bước 1 (N4): ReadyAt ──

    [Fact]
    public async Task Assign_SetsReadyAt_ForFirstStageOnly_ThenNoGateSubmitMakesNextStageReady()
    {
        var f = new Fixture();
        await f.AssignPageOne();

        f.Cell(f.Pencil, 0).ReadyAt.Should().NotBeNull("Pencil không có tiền đề");
        f.Cell(f.Ink, 0).ReadyAt.Should().BeNull("Pencil chưa duyệt");
        f.Cell(f.Lettering, 0).ReadyAt.Should().BeNull();

        (await f.Start(f.Cell(f.Pencil, 0), f.ArtistId)).IsSuccess.Should().BeTrue();
        f.Cell(f.Pencil, 0).ReadyAt.Should().BeNull("đã bắt đầu");
        (await f.Submit(f.ArtistId, f.Cell(f.Pencil, 0))).IsSuccess.Should().BeTrue();

        // Pencil không cổng duyệt: nộp là duyệt, Ink và Lettering của trang 1 sẵn sàng
        f.Cell(f.Ink, 0).ReadyAt.Should().NotBeNull();
        f.Cell(f.Lettering, 0).ReadyAt.Should().NotBeNull();
        f.Cell(f.Color, 0).ReadyAt.Should().BeNull("Ink chưa duyệt");
    }

    [Fact]
    public async Task Submit_NoGateStageWithAiArtwork_GoesToReview_NotAutoApproved()
    {
        // Luật 2 (KE_HOACH_AI_SINH_ANH): Ink không cổng duyệt, nhưng trang có version lấy từ nháp ảnh AI → Editor phải duyệt
        var f = new Fixture();
        await f.AssignPageOne();
        (await f.Start(f.Cell(f.Pencil, 0), f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, f.Cell(f.Pencil, 0))).IsSuccess.Should().BeTrue();

        var ai = AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), f.Chapter.Id, f.Pages[0].Id,
            f.Ink.Id, 2, null, "ai.png", f.ArtistId, sourceAiImageDraftId: Guid.NewGuid());
        ai.CreatedAt = DateTime.UtcNow.AddYears(1);
        f.Artwork.Add(ai);

        var ink = f.Cell(f.Ink, 0);
        (await f.Start(ink, f.ArtistId)).IsSuccess.Should().BeTrue();
        var result = await f.Submit(f.ArtistId, ink);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        ink.Status.Should().Be(StageTaskStatus.Submitted);
        f.Submissions.Single(s => s.StageTaskId == ink.Id).Status.Should().Be(SubmissionStatus.Pending);
        f.Cell(f.Color, 0).ReadyAt.Should().BeNull("Ink chưa được duyệt");

        // Editor duyệt được dù bước không có cổng, và bước sau mở như bình thường
        (await f.Approve(ink, f.EditorId)).IsSuccess.Should().BeTrue();
        ink.Status.Should().Be(StageTaskStatus.Approved);
        f.Cell(f.Color, 0).ReadyAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Submit_NoGateStageWithAiArtwork_PassWithMark_BypassesPassWithMark_HoldsForEditor_AndLegacyMarksStillAck()
    {
        // Luật 2 (456.11): khi có AI, bỏ qua PassWithMark — ô luôn giữ chờ Editor duyệt, aiMarked = false.
        // Dữ liệu + luồng xác nhận dấu của các lần nộp cũ (AiMarked = true) vẫn giữ nguyên.
        var f = new Fixture();
        f.SeriesEntity.SetAiReviewMode(AiReviewMode.PassWithMark);
        var ai = AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), f.Chapter.Id, f.Pages[0].Id,
            f.Ink.Id, 2, null, "ai.png", f.ArtistId, sourceAiImageDraftId: Guid.NewGuid());
        ai.CreatedAt = DateTime.UtcNow.AddYears(1);
        f.Artwork.Add(ai);

        (await f.Generate()).IsSuccess.Should().BeTrue();
        (await f.Assign(false,
            f.Lot(f.Pencil, f.ArtistId, f.Cell(f.Pencil, 0), f.Cell(f.Pencil, 1)),
            f.Lot(f.Ink, f.ArtistId, f.Cell(f.Ink, 0), f.Cell(f.Ink, 1)),
            f.Lot(f.Color, f.ArtistId, f.Cell(f.Color, 0), f.Cell(f.Color, 1)))).IsSuccess.Should().BeTrue();
        foreach (var i in new[] { 0, 1 }) (await f.Start(f.Cell(f.Pencil, i), f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, f.Cell(f.Pencil, 0), f.Cell(f.Pencil, 1))).IsSuccess.Should().BeTrue();
        foreach (var i in new[] { 0, 1 }) (await f.Start(f.Cell(f.Ink, i), f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, f.Cell(f.Ink, 0), f.Cell(f.Ink, 1))).IsSuccess.Should().BeTrue();

        var ink = f.Cell(f.Ink, 0);
        ink.Status.Should().Be(StageTaskStatus.Submitted, "có AI phải giữ chờ Editor ngay cả khi Series đặt PassWithMark");
        var sub = f.Submissions.Single(s => s.StageTaskId == ink.Id);
        (sub.AiMarked, sub.Status).Should().Be((false, SubmissionStatus.Pending));
        (await f.Start(f.Cell(f.Color, 0), f.ArtistId)).IsSuccess.Should().BeFalse("Ink trang 1 chưa duyệt nên Color trang 1 chưa bắt đầu được");
        f.Cell(f.Ink, 1).Status.Should().Be(StageTaskStatus.Approved, "trang 2 không có AI vẫn tự duyệt");

        var color1 = f.Cell(f.Color, 1);
        (await f.Start(color1, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, color1)).IsSuccess.Should().BeTrue();
        await f.SubmitLettering(1);

        // Kiểm tra luồng xác nhận dấu cũ (legacy AiMarked = true): vẫn chặn cổng sau tới khi Editor xác nhận
        var legacyCell = StageTask.Create(f.SeriesEntity.Id, f.Chapter.Id, f.Ink.Id, f.Pages[1].Id);
        var legacyLot = f.Lots.First(l => l.PipelineStageId == f.Ink.Id);
        legacyCell.AssignTo(legacyLot.Id, prerequisitesApproved: true);
        legacyCell.Start(prerequisitesApproved: true);
        var legacyMark = StageTaskSubmission.Create(legacyCell.Id, f.Chapter.Id, f.ArtistId, 1, null, autoApproved: true, aiMarked: true);
        legacyCell.Submit(legacyMark.Id, isApprovalGate: false);
        f.Tasks.Add(legacyCell);
        f.Submissions.Add(legacyMark);

        var marks = await new GetUnreviewedAiMarksQueryHandler(f.Db.Object).Handle(new(f.Chapter.Id), default);
        marks.Value.Should().ContainSingle().Which.Should().Match<AiMarkDto>(m => m.TaskId == legacyCell.Id && m.PageNumber == 2);
        var blockedGate = await f.Approve(color1, f.EditorId);
        blockedGate.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        blockedGate.ErrorMessage.Should().Contain("ảnh AI");

        (await AckAi(f, f.ArtistId, legacyMark.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden, "BR-06");
        var ack = await AckAi(f, f.EditorId, legacyMark.Id);
        ack.IsSuccess.Should().BeTrue(ack.ErrorMessage);
        (legacyMark.AiReviewedByUserId, legacyMark.AiReviewedAt.HasValue).Should().Be((f.EditorId, true));
        (await AckAi(f, f.EditorId, legacyMark.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "xác nhận một lần");
        (await new GetUnreviewedAiMarksQueryHandler(f.Db.Object).Handle(new(f.Chapter.Id), default)).Value.Should().BeEmpty();
        (await f.Approve(color1, f.EditorId)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Submit_NoGateStageWithAiArtwork_PassWithMark_NoGateAhead_HoldsForReview()
    {
        // Không còn cổng duyệt nào phía sau để xác nhận dấu → giữ chờ duyệt như HoldForReview, không để AI lọt qua
        var f = new Fixture();
        f.SeriesEntity.SetAiReviewMode(AiReviewMode.PassWithMark);
        f.Color.UpdateDetails("Color", null, WorkspaceRole.Artist, isApprovalGate: false, null);
        f.Review.UpdateDetails("Review", null, WorkspaceRole.Editor, isApprovalGate: false, null);
        await f.AssignPageOne();
        (await f.Start(f.Cell(f.Pencil, 0), f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, f.Cell(f.Pencil, 0))).IsSuccess.Should().BeTrue();
        var ai = AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), f.Chapter.Id, f.Pages[0].Id,
            f.Ink.Id, 2, null, "ai.png", f.ArtistId, sourceAiImageDraftId: Guid.NewGuid());
        ai.CreatedAt = DateTime.UtcNow.AddYears(1);
        f.Artwork.Add(ai);

        var ink = f.Cell(f.Ink, 0);
        (await f.Start(ink, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, ink)).IsSuccess.Should().BeTrue();

        ink.Status.Should().Be(StageTaskStatus.Submitted);
        var submission = f.Submissions.Single(s => s.StageTaskId == ink.Id);
        (submission.Status, submission.AiMarked).Should().Be((SubmissionStatus.Pending, false));
    }

    private static Task<Result<IReadOnlyList<Guid>>> AckAi(Fixture f, Guid userId, params Guid[] submissionIds) =>
        new AcknowledgeAiMarksCommandHandler(f.Db.Object).Handle(new AcknowledgeAiMarksCommand(f.Chapter.Id, submissionIds, userId), default);

    private static Task<Result<IReadOnlyList<Guid>>> ClearAi(Fixture f, Guid userId, params Guid[] assetReferenceIds) =>
        new ClearPanelAiMarksCommandHandler(f.Db.Object).Handle(new ClearPanelAiMarksCommand(f.Chapter.Id, assetReferenceIds, userId), default);

    [Fact]
    public async Task Submit_FinalPixelStage_PanelThatUsedAiBackground_MustDeclare_KeptHoldsAndFlagsPage()
    {
        // TASK-425.29: panel 1 trang 1 dùng ảnh "chỉ nền" AI ở Pencil. Ink là bước vẽ cuối có điểm ảnh vào bản cuối (không cổng):
        // nộp Ink phải trả lời "Bản này có giữ nền AI không?"; giữ → Editor phải duyệt và trang bật HasAiInFinal.
        var f = new Fixture();
        f.Ink.SetAiImage(AiImageTool.LineArt, true);
        var page = f.Pages[0];
        var panel = f.Panels.Single(p => p.PageId == page.Id);
        f.Artwork.RemoveAll(r => r.PageId == page.Id && r.PipelineStageId == f.Ink.Id);
        await f.AssignPageOne();
        (await f.Start(f.Cell(f.Pencil, 0), f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, f.Cell(f.Pencil, 0))).IsSuccess.Should().BeTrue();

        var draft = AiImageDraft.Create(Guid.NewGuid(), f.SeriesEntity.Id, f.Chapter.Id, page.Id, panel.Id, f.Pencil.Id,
            AiImageTool.TextToImage, AiImageDraftPurpose.Draft, backgroundOnly: true, f.ArtistId, null, "phòng học trống",
            "text-to-image@1", "[]", "[]", null, null, "gemini", "model");
        f.AiDrafts.Add(draft);
        AssetReference Add(PipelineStage stage, int n, Guid? sourceDraft = null)
        {
            var r = AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), f.Chapter.Id, page.Id, stage.Id, n, null, $"{stage.Slug}{n}.png",
                f.ArtistId, panel.Id, sourceAiImageDraftId: sourceDraft);
            r.CreatedAt = DateTime.UtcNow.AddYears(1);
            f.Artwork.Add(r);
            return r;
        }
        Add(f.Pencil, 1, draft.Id);
        var inkV1 = Add(f.Ink, 1);
        var ink = f.Cell(f.Ink, 0);
        (await f.Start(ink, f.ArtistId)).IsSuccess.Should().BeTrue();
        Task<Result<IReadOnlyList<AiImageProvenanceRules.AiBackgroundQuestion>>> Questions() =>
            new GetAiBackgroundQuestionsQueryHandler(f.Db.Object).Handle(new(f.Chapter.Id, [ink.Id]), default);
        Task<Result<IReadOnlyList<StageTaskDto>>> Submit(params AiBackgroundAnswerDto[] answers) =>
            new SubmitStageTasksCommandHandler(f.Db.Object, f.PageRepo.Object, Mock.Of<PanelForge.Application.Common.Interfaces.Services.IAssetStorage>(), Mock.Of<PanelForge.Application.Common.Interfaces.Services.IImageThumbnailer>()).Handle(
                new SubmitStageTasksCommand(f.Chapter.Id, [ink.Id], f.ArtistId, answers), default);

        (await Questions()).Value.Should().ContainSingle().Which.Should().Match<AiImageProvenanceRules.AiBackgroundQuestion>(
            q => q.PanelId == panel.Id && q.AssetReferenceId == inkV1.Id && q.PageNumber == 1);
        (await new GetAiBackgroundQuestionsQueryHandler(f.Db.Object).Handle(new(f.Chapter.Id, [f.Cell(f.Pencil, 0).Id]), default))
            .Value.Should().BeEmpty("chỉ hỏi ở bước vẽ cuối");

        var missing = await Submit();
        missing.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        missing.ErrorMessage.Should().Contain("giữ nền AI").And.Contain("trang 1 panel 1");
        (ink.Status, inkV1.AiBackgroundKept).Should().Be((StageTaskStatus.InProgress, (bool?)null));

        var result = await Submit(new AiBackgroundAnswerDto(panel.Id, true));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        ink.Status.Should().Be(StageTaskStatus.Submitted, "giữ nền AI = bước có AI, Editor phải duyệt (luật 2)");
        (inkV1.AiBackgroundKept, inkV1.AiBackgroundAnsweredByUserId, inkV1.AiBackgroundAnsweredAt.HasValue)
            .Should().Be(((bool?)true, (Guid?)f.ArtistId, true));
        async Task<bool> AiInFinal() => (await AiImageProvenanceRules.PageFlagsAsync(f.Db.Object, [page.Id], default))[page.Id].HasAiInFinal;
        (await AiInFinal()).Should().BeTrue();
        (await Questions()).Value.Should().BeEmpty("version đã khai báo thì không hỏi lại");

        // Version mới vẽ lại nền bằng tay, rút bài và nộp lại với khai báo không giữ → cờ tính theo lần nộp hiện hành nên tắt
        var inkV2 = Add(f.Ink, 2);
        (await Questions()).Value.Should().ContainSingle().Which.AssetReferenceId.Should().Be(inkV2.Id);
        (await new WithdrawStageTaskCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, ink.Id, f.ArtistId), default))
            .IsSuccess.Should().BeTrue();
        (await Submit(new AiBackgroundAnswerDto(panel.Id, false))).IsSuccess.Should().BeTrue();
        (await AiInFinal()).Should().BeFalse();
    }

    [Fact]
    public async Task ClearPanelAiMarks_EditorClearsDownloadedAiOfOnePanel_PageFlagsAndRule2Recompute()
    {
        // TASK-425.28: panel 1 của trang 1 từng dựa trên ảnh AI tải về (v1), Artist vẽ lại (v2). Editor gỡ dấu theo panel khi duyệt:
        // gỡ luôn v1, bước Ink của trang không còn "có AI", cờ trang tính lại. Ảnh AI dùng nguyên thì không gỡ được.
        var f = new Fixture();
        f.Ink.SetAiImage(AiImageTool.LineArt, true);
        var page = f.Pages[0];
        var panel = f.Panels.Single(p => p.PageId == page.Id);
        f.Artwork.RemoveAll(r => r.PageId == page.Id && r.PipelineStageId == f.Ink.Id);
        AssetReference Version(int n, Guid[]? downloads = null, Guid? draft = null)
        {
            var r = AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), f.Chapter.Id, page.Id, f.Ink.Id, n, null, $"v{n}.png",
                f.ArtistId, panel.Id, sourceAiImageDraftId: draft, aiDownloadDraftIds: downloads);
            r.CreatedAt = DateTime.UtcNow.AddYears(1);
            f.Artwork.Add(r);
            return r;
        }
        var v1 = Version(1, [Guid.NewGuid()]);
        Task<bool> InkHasAi() => AiImageProvenanceRules.RequiresAiReviewAsync(
            f.Db.Object, f.Ink.Id, [page.Id],
            f.Artwork.Where(r => r.PipelineStageId == f.Ink.Id && r.PageId == page.Id).Select(r => r.Id).ToList(),
            ct: default);
        async Task<bool> AiInFinal() => (await AiImageProvenanceRules.PageFlagsAsync(f.Db.Object, [page.Id], default))[page.Id].HasAiInFinal;
        (await InkHasAi()).Should().BeTrue();
        (await AiInFinal()).Should().BeTrue("v1 mang dấu tải AI đang là bản hiện hành");

        var v2 = Version(2);
        (await AiInFinal()).Should().BeFalse("bản hiện hành v2 là bản vẽ tay thay thế v1 (TASK-455 mục 1)");
        (await InkHasAi()).Should().BeTrue("Luật 2 vẫn giữ cờ vì v1 từng tải AI chưa gỡ");

        (await ClearAi(f, f.ArtistId, v2.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden, "BR-06: người tải lên không tự gỡ");
        v1.AiMarkClearedAt.Should().BeNull("tất cả hoặc không");

        var cleared = await ClearAi(f, f.EditorId, v2.Id);

        cleared.IsSuccess.Should().BeTrue(cleared.ErrorMessage);
        cleared.Value.Should().Equal([v1.Id], "gỡ cả version trước của panel; v2 vốn không mang dấu");
        (v1.AiMarkClearedByUserId, v1.AiMarkClearedAt.HasValue, v1.HasAiLineage).Should().Be((f.EditorId, true, false));
        v1.AiDownloadDraftIds.Should().ContainSingle("nguồn tải AI vẫn giữ nguyên (BR-01)");
        (await InkHasAi()).Should().BeFalse();
        (await AiInFinal()).Should().BeFalse();
        (await ClearAi(f, f.EditorId, v2.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "gỡ một lần");

        var v3 = Version(3, draft: Guid.NewGuid());
        (await ClearAi(f, f.EditorId, v3.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "ảnh AI dùng nguyên không gỡ được");
        (await InkHasAi()).Should().BeTrue();
    }

    [Fact]
    public async Task AutoAssignPlan_SplitsContiguousPages_KeepsSameArtistAcrossStages_AndCanBeApplied()
    {
        var f = new Fixture();
        var secondArtist = Guid.NewGuid();
        f.AddMember(secondArtist, WorkspaceRole.Artist);
        f.Pages.Add(Page.CreateNew(f.Chapter.Id, 3, default, 1200, 1800, 300));
        f.Pages.Add(Page.CreateNew(f.Chapter.Id, 4, default, 1200, 1800, 300));
        await f.Generate();

        var plan = (await f.Plan()).Value!;

        var pencil = plan.Lots.Where(l => l.PipelineStageId == f.Pencil.Id).ToList();
        pencil.Select(l => l.PageNumbers).Should().BeEquivalentTo(new[] { new[] { 1, 2 }, new[] { 3, 4 } });
        pencil.Select(l => l.AssigneeUserId).Should().BeEquivalentTo(new[] { f.ArtistId, secondArtist });
        var ink = plan.Lots.Where(l => l.PipelineStageId == f.Ink.Id).ToList();
        ink.Single(l => l.PageNumbers.Contains(1)).AssigneeUserId.Should().Be(pencil.Single(l => l.PageNumbers.Contains(1)).AssigneeUserId);
        plan.Lots.Single(l => l.PipelineStageId == f.Review.Id).AssigneeUserId.Should().Be(f.EditorId);
        plan.Lots.Should().NotContain(l => l.AssigneeUserId == f.PendingArtistId);
        plan.Skipped.Should().BeEmpty();
        f.Lots.Should().BeEmpty("lập phương án không được ghi gì");

        var applied = await f.Assign(false, plan.Lots.Select(l =>
            new StageTaskLotRequest(l.PipelineStageId, l.AssigneeUserId, l.TaskIds)).ToArray());
        applied.IsSuccess.Should().BeTrue(applied.ErrorMessage);
        f.Tasks.Should().OnlyContain(t => t.Status == StageTaskStatus.Assigned);
    }

    [Fact]
    public async Task AutoAssignPlan_PrefersLessLoadedMember_AndFallsBackToArtistForLettering()
    {
        var f = new Fixture();
        var secondArtist = Guid.NewGuid();
        f.AddMember(secondArtist, WorkspaceRole.Artist);
        f.RemoveMember(f.LettererId);
        await f.Generate();
        (await f.Assign(false, f.Lot(f.Color, f.ArtistId, f.Cell(f.Color, 0), f.Cell(f.Color, 1)))).IsSuccess.Should().BeTrue();

        var plan = (await f.Plan()).Value!;

        var pencil = plan.Lots.Single(l => l.PipelineStageId == f.Pencil.Id);
        pencil.AssigneeUserId.Should().Be(secondArtist, "người kia đang giữ 2 ô Color");
        pencil.TaskIds.Should().HaveCount(2);
        pencil.OpenWorkUnits.Should().Be(0);
        plan.Lots.Single(l => l.PipelineStageId == f.Ink.Id).AssigneeUserId.Should().Be(secondArtist, "Ink nối đúng người vẽ Pencil");
        // BR-31: không có Letterer thì Artist tự đặt chữ, Lettering không bị bỏ qua
        plan.Skipped.Should().BeEmpty();
        plan.Lots.Where(l => l.PipelineStageId == f.Lettering.Id).SelectMany(l => l.TaskIds).Should().HaveCount(2);
        plan.Lots.Where(l => l.PipelineStageId == f.Lettering.Id)
            .Select(l => l.AssigneeUserId).Should().OnlyContain(id => id == f.ArtistId || id == secondArtist);
    }

    [Fact]
    public async Task AutoAssignPlan_BalancesByPanelCount()
    {
        var f = new Fixture();
        f.AddMember(Guid.NewGuid(), WorkspaceRole.Artist);
        f.Pages.Add(Page.CreateNew(f.Chapter.Id, 3, default, 1200, 1800, 300));
        f.Pages.Add(Page.CreateNew(f.Chapter.Id, 4, default, 1200, 1800, 300));
        for (var i = 2; i <= 6; i++)
            f.Panels.Add(Panel.Create(f.Pages[0].Id, i, i, "{\"x\":0,\"y\":0,\"width\":10,\"height\":10}"));
        await f.Generate();

        var pencil = (await f.Plan()).Value!.Lots.Where(l => l.PipelineStageId == f.Pencil.Id).ToList();

        pencil.Select(l => l.WorkUnits).Should().BeEquivalentTo(new[] { 6, 3 }, "trang 1 có 6 panel, nặng bằng ba trang còn lại cộng lại");
        pencil.Select(l => l.PageNumbers.Count).Should().BeEquivalentTo(new[] { 1, 3 });
    }

    [Fact]
    public async Task AutoAssignPlan_TieGoesToMemberAssignedLongestAgo_NotLowestId()
    {
        var f = new Fixture();
        var secondArtist = Guid.NewGuid();
        f.AddMember(secondArtist, WorkspaceRole.Artist);
        f.Pages.Add(Page.CreateNew(f.Chapter.Id, 3, default, 1200, 1800, 300));
        f.Lots.Add(StageTaskLot.Create(f.Chapter.SeriesId, Guid.NewGuid(), f.Pencil.Id, f.ArtistId, WorkspaceRole.Artist,
            f.ProducerId, null, null));
        await f.Generate();

        var pencil = (await f.Plan()).Value!.Lots.Where(l => l.PipelineStageId == f.Pencil.Id).ToList();

        pencil.Single(l => l.AssigneeUserId == secondArtist).PageNumbers.Should().Equal(1, 2);
        pencil.Single(l => l.AssigneeUserId == f.ArtistId).PageNumbers.Should().Equal(3);
    }

    [Fact]
    public async Task AutoAssignPlan_SuggestsDueDateBackFromReleaseDate()
    {
        var f = new Fixture();
        f.Chapter.UpdateDetails("Chương 1", new DateOnly(2027, 1, 20));
        // Ca này kiểm đường găng theo ngày lịch giờ UTC; lịch làm việc Studio có test riêng (StudioCalendarTests).
        var studio = StudioWorkspace.Create("Studio A", f.ProducerId);
        typeof(StudioWorkspace).GetProperty(nameof(StudioWorkspace.Id))!.SetValue(studio, f.WorkspaceId);
        studio.SetSchedule("UTC", StudioWorkspace.DefaultDigestHour, skipWeekends: false);
        f.Db.Setup(d => d.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { studio }));
        f.Ink.UpdateDetails("Ink", null, WorkspaceRole.Artist, false, 2);
        f.Color.UpdateDetails("Color", null, WorkspaceRole.Artist, true, 3);
        f.Lettering.UpdateDetails("Lettering", null, WorkspaceRole.Letterer, false, 1);
        f.Review.UpdateDetails("Review", null, WorkspaceRole.Editor, true, 2);
        await f.Generate();

        var plan = (await f.Plan()).Value!;

        plan.Lots.First(l => l.PipelineStageId == f.Pencil.Id).SuggestedDueDate
            .Should().Be(new DateTime(2027, 1, 13, 23, 59, 0, DateTimeKind.Utc), "trừ max(Ink 2 + Color 3, Lettering 1) + Review 2 ngày");
        plan.Lots.Single(l => l.PipelineStageId == f.Review.Id).SuggestedDueDate
            .Should().Be(new DateTime(2027, 1, 20, 23, 59, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task ReleaseMemberCells_NotifiesSeriesEditor_AndPlanProposesReplacement()
    {
        var f = new Fixture();
        var producer = Guid.NewGuid();
        var replacement = Guid.NewGuid();
        f.AddMember(producer, WorkspaceRole.Producer);
        f.AddMember(replacement, WorkspaceRole.Artist);
        await f.AssignPageOne();
        var seriesIds = new[] { f.Chapter.SeriesId };
        f.RemoveMember(f.ArtistId);
        f.Notifications.Clear();

        await TaskGridRules.ReleaseMemberCellsAsync(f.Db.Object, f.ArtistId, f.WorkspaceId, seriesIds, default);

        f.Notifications.Where(n => n.Title == "Có 3 ô cần giao lại").Select(n => n.UserId)
            .Should().BeEquivalentTo(new[] { f.EditorId }, "Producer và Owner nhận thông báo gộp ở MemberWorkRelease");
        var plan = (await f.Plan()).Value!;
        plan.Lots.Where(l => l.PipelineStageId == f.Pencil.Id).Should().OnlyContain(l => l.AssigneeUserId == replacement);
    }

    /// <summary>
    /// TASK-53: series "màu N trang đầu" chỉ sinh ô Color cho N trang đầu. Trang không màu đi xuyên qua Color (như công đoạn tắt):
    /// Letter ghép với Ink, và duyệt cấp chương không chờ Color của trang đó.
    /// </summary>
    [Fact]
    public async Task ColorFirstPages_ColorOnlyOnFirstPages_PlainPageSkipsColor()
    {
        var f = new Fixture();
        f.SeriesEntity.SetColorMode(SeriesColorMode.ColorFirstPages, 1);

        (await f.Generate()).IsSuccess.Should().BeTrue();
        f.Tasks.Where(t => t.PipelineStageId == f.Color.Id).Select(t => t.PageId).Should().Equal(f.Pages[0].Id);
        f.Tasks.Count(t => t.PipelineStageId == f.Ink.Id).Should().Be(2);

        (await f.Assign(false, f.Lot(f.Pencil, f.ArtistId, f.Cell(f.Pencil, 0), f.Cell(f.Pencil, 1)),
            f.Lot(f.Ink, f.ArtistId, f.Cell(f.Ink, 0), f.Cell(f.Ink, 1)), f.Lot(f.Color, f.ArtistId, f.Cell(f.Color, 0))))
            .IsSuccess.Should().BeTrue();
        foreach (var stage in new[] { f.Pencil, f.Ink })
        {
            foreach (var i in new[] { 0, 1 }) (await f.Start(f.Cell(stage, i), f.ArtistId)).IsSuccess.Should().BeTrue();
            (await f.Submit(f.ArtistId, f.Cell(stage, 0), f.Cell(stage, 1))).IsSuccess.Should().BeTrue();
        }
        (await f.Start(f.Cell(f.Color, 0), f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, f.Cell(f.Color, 0))).IsSuccess.Should().BeTrue();
        await f.SubmitLettering(0, 1);
        f.Cell(f.Lettering, 1).Status.Should().Be(StageTaskStatus.Approved, "trang 2 không màu: Letter ghép với Ink");

        var review = new ConfirmChapterReviewCommandHandler(f.Db.Object);
        (await review.Handle(new(f.Chapter.Id, f.EditorId), default)).ErrorCode
            .Should().Be(ResultErrorCodes.Conflict, "Color trang 1 chưa duyệt");
        (await f.Approve(f.Cell(f.Color, 0), f.EditorId)).IsSuccess.Should().BeTrue();
        var confirmed = await review.Handle(new(f.Chapter.Id, f.EditorId), default);
        confirmed.IsSuccess.Should().BeTrue(confirmed.ErrorMessage);
    }

    /// <summary>TASK-53: giảm số trang màu rồi sinh lại thì ô Color chưa giao của trang không còn màu bị huỷ.</summary>
    [Fact]
    public async Task ColorFirstPages_Regenerate_CancelsUnassignedColorOfPagesNoLongerColored()
    {
        var f = new Fixture();
        f.SeriesEntity.SetColorMode(SeriesColorMode.ColorFirstPages, 2);
        (await f.Generate()).IsSuccess.Should().BeTrue();
        f.Cell(f.Color, 1).Status.Should().Be(StageTaskStatus.Unassigned);

        f.SeriesEntity.SetColorMode(SeriesColorMode.ColorFirstPages, 1);
        (await f.Generate()).Value!.Cancelled.Should().Be(1);
        f.Cell(f.Color, 1).Status.Should().Be(StageTaskStatus.Cancelled);
        f.Cell(f.Color, 0).Status.Should().Be(StageTaskStatus.Unassigned);
    }

    [Fact]
    public async Task Generate_CreatesPageCellsAndOneChapterCell_AndIsIdempotent()
    {
        var f = new Fixture();

        var first = await f.Generate();
        first.Value!.Created.Should().Be(4 * 2 + 1);
        f.Tasks.Count(t => t.PipelineStageId == f.Review.Id && t.PageId == null).Should().Be(1);

        var second = await f.Generate();
        second.Value!.Created.Should().Be(0);
        f.Tasks.Should().HaveCount(9);
    }

    [Fact]
    public async Task Generate_CancelsCellsOfDeletedPage()
    {
        var f = new Fixture();
        await f.Generate();
        var removed = f.Pages[1];
        f.Pages.Remove(removed);

        var result = await f.Generate();

        result.Value!.Cancelled.Should().Be(4);
        f.Tasks.Where(t => t.PageId == removed.Id).Should().OnlyContain(t => t.Status == StageTaskStatus.Cancelled);
    }

    [Fact]
    public async Task AssignLots_DryRun_ValidatesWithoutSaving()
    {
        var f = new Fixture();
        await f.Generate();

        var result = await f.Assign(true, f.Lot(f.Pencil, f.ArtistId, f.Cell(f.Pencil, 0), f.Cell(f.Pencil, 1)));

        result.IsSuccess.Should().BeTrue();
        result.Value!.TaskCount.Should().Be(2);
        f.Lots.Should().BeEmpty();
        f.Tasks.Should().OnlyContain(t => t.Status == StageTaskStatus.Unassigned);
    }

    /// <summary>ASG-07 (A10): chương chưa qua Gate 1 thì không giao lô được, kể cả thử trước (dryRun).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AssignLots_BeforeGate1_IsConflict_AndChangesNothing(bool dryRun)
    {
        var f = new Fixture();
        await f.Generate();
        typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(f.Chapter, ChapterStatus.PreProduction);

        var result = await f.Assign(dryRun, f.Lot(f.Pencil, f.ArtistId, f.Cell(f.Pencil, 0)));

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("chưa bắt đầu sản xuất");
        f.Lots.Should().BeEmpty();
        f.Tasks.Should().OnlyContain(t => t.Status == StageTaskStatus.Unassigned);
    }

    [Fact]
    public async Task AssignLots_ArtistCanHoldLettering_BR31()
    {
        var f = new Fixture();
        await f.Generate();

        (await f.Assign(false, f.Lot(f.Lettering, f.ArtistId, f.Cell(f.Lettering, 0)))).IsSuccess.Should().BeTrue();
        f.Lots.Single().AssigneeUserId.Should().Be(f.ArtistId);
    }

    [Fact]
    public async Task AssignLots_WrongRole_PendingMember_OrTaskInTwoLots_IsRejected_AllOrNothing()
    {
        var f = new Fixture();
        await f.Generate();

        // Plan 41: không còn kiểm vai nghề; người giữ Duyệt không nhận việc vẽ, cả lần giao bị huỷ (SWS-D6)
        (await f.Assign(false,
                f.Lot(f.Lettering, f.ArtistId, f.Cell(f.Lettering, 0)),
                f.Lot(f.Pencil, f.EditorId, f.Cell(f.Pencil, 0))))
            .ErrorCode.Should().Be(ResultErrorCodes.WorkConflict);
        f.Cell(f.Lettering, 0).Status.Should().Be(StageTaskStatus.Unassigned);
        f.Lots.Should().BeEmpty();
        f.Cell(f.Pencil, 0).Status.Should().Be(StageTaskStatus.Unassigned);

        (await f.Assign(false, f.Lot(f.Pencil, f.PendingArtistId, f.Cell(f.Pencil, 0))))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        (await f.Assign(false,
                f.Lot(f.Pencil, f.ArtistId, f.Cell(f.Pencil, 0)),
                f.Lot(f.Pencil, f.ArtistId, f.Cell(f.Pencil, 0))))
            .IsSuccess.Should().BeFalse();
    }

    /// <summary>BR-19: Pencil xong mở cùng lúc Ink và Lettering; Color chờ Ink.</summary>
    [Fact]
    public async Task Flow_PencilApproved_OpensInkAndLetteringInParallel_ColorWaitsForInk()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        var pencil = f.Cell(f.Pencil, 0);
        var ink = f.Cell(f.Ink, 0);
        var color = f.Cell(f.Color, 0);
        var lettering = f.Cell(f.Lettering, 0);

        (await f.Start(ink, f.ArtistId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await f.Start(lettering, f.LettererId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        (await f.Start(pencil, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, pencil)).IsSuccess.Should().BeTrue();
        pencil.Status.Should().Be(StageTaskStatus.Approved, "Pencil không có cổng duyệt nên nộp là tự duyệt");

        (await f.Start(ink, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Start(lettering, f.LettererId)).IsSuccess.Should().BeTrue();
        (await f.Start(color, f.ArtistId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        (await f.Submit(f.ArtistId, ink)).IsSuccess.Should().BeTrue();
        (await f.Start(color, f.ArtistId)).IsSuccess.Should().BeTrue();

        var grid = await new GetChapterTaskGridQueryHandler(f.Db.Object).Handle(new GetChapterTaskGridQuery(f.Chapter.Id), default);
        grid.Value!.Stages.Single(s => s.Id == f.Review.Id).PrerequisiteStageIds
            .Should().BeEquivalentTo([f.Color.Id, f.Lettering.Id]);
        grid.Value.Lots.Single(l => l.PipelineStageId == f.Pencil.Id).Status.Should().Be(StageTaskLotStatus.Completed);
    }

    [Fact]
    public async Task Start_And_Submit_ByOtherUser_IsForbidden()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        var pencil = f.Cell(f.Pencil, 0);

        (await f.Start(pencil, f.LettererId)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        await f.Start(pencil, f.ArtistId);
        (await f.Submit(f.LettererId, pencil)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    /// <summary>Nộp nhiều ô: tất cả hoặc không, nhưng 409 liệt kê đủ mọi trang chưa đạt.</summary>
    [Fact]
    public async Task Submit_ManyCellsWithoutArtwork_ListsEveryBlockedPage()
    {
        var f = new Fixture();
        (await f.Generate()).IsSuccess.Should().BeTrue();
        var p1 = f.Cell(f.Pencil, 0);
        var p2 = f.Cell(f.Pencil, 1);
        (await f.Assign(false, f.Lot(f.Pencil, f.ArtistId, p1, p2))).IsSuccess.Should().BeTrue();
        await f.Start(p1, f.ArtistId);
        await f.Start(p2, f.ArtistId);
        f.Artwork.RemoveAll(r => r.PipelineStageId == f.Pencil.Id);

        var result = await f.Submit(f.ArtistId, p1, p2);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("Trang 1").And.Contain("Trang 2");
        p1.Status.Should().Be(StageTaskStatus.InProgress);
        p2.Status.Should().Be(StageTaskStatus.InProgress);
    }

    /// <summary>CF2: ô cấp Trang của Artist không nộp được khi trang chưa có artwork ở công đoạn đó (như V2).</summary>
    [Fact]
    public async Task Submit_ArtistCellWithoutArtwork_IsBlocked_AndCellStaysInProgress()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        var pencil = f.Cell(f.Pencil, 0);
        await f.Start(pencil, f.ArtistId);
        f.Artwork.RemoveAll(r => r.PipelineStageId == f.Pencil.Id);

        var result = await f.Submit(f.ArtistId, pencil);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("Trang 1").And.Contain("artwork");
        pencil.Status.Should().Be(StageTaskStatus.InProgress);
    }

    /// <summary>TASK-74.3: nộp Pencil một trang chỉ xét khung của trang đó; trang khác chưa vẽ, dòng thoại chưa gắn khung không chặn.</summary>
    [Fact]
    public async Task Submit_Pencil_OtherPageUnfinished_DoesNotBlockThisPage()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        f.Artwork.RemoveAll(r => r.PipelineStageId == f.Pencil.Id && r.PageId == f.Pages[1].Id);
        f.Panels.RemoveAll(p => p.PageId == f.Pages[1].Id);
        f.ScriptLines.Add(ScriptLine.Create(f.Chapter.Id, 1, dialogueText: "Chưa gắn khung"));
        var pencil = f.Cell(f.Pencil, 0);
        await f.Start(pencil, f.ArtistId);

        var result = await f.Submit(f.ArtistId, pencil);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    /// <summary>TASK-74.3: trang có khung chưa đặt vị trí thì chặn, báo đúng số khung.</summary>
    [Fact]
    public async Task Submit_Pencil_PanelWithoutPosition_IsBlocked()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        f.Panels.Add(Panel.Create(f.Pages[0].Id, 2, 2, "{}"));
        var pencil = f.Cell(f.Pencil, 0);
        await f.Start(pencil, f.ArtistId);

        var result = await f.Submit(f.ArtistId, pencil);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("Trang 1").And.Contain("Khung 2 chưa có vị trí");
    }

    /// <summary>TASK-74.3: không có ảnh cả trang thì mọi khung phải có ảnh riêng; khung thiếu ảnh bị nêu tên.</summary>
    [Fact]
    public async Task Submit_Pencil_PanelWithoutArtwork_IsBlocked_UntilEveryPanelHasOne()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        var page = f.Pages[0];
        var first = f.Panels.Single(p => p.PageId == page.Id);
        var second = Panel.Create(page.Id, 2, 2, "{\"x\":10,\"y\":0,\"width\":10,\"height\":10}");
        f.Panels.Add(second);
        f.Artwork.RemoveAll(r => r.PipelineStageId == f.Pencil.Id && r.PageId == page.Id);
        f.Artwork.Add(AssetReference.Create(Guid.NewGuid(), f.WorkspaceId, f.Chapter.Id, page.Id, f.Pencil.Id, 1, null,
            "k1.png", f.ArtistId, panelId: first.Id));
        var pencil = f.Cell(f.Pencil, 0);
        await f.Start(pencil, f.ArtistId);

        (await f.Submit(f.ArtistId, pencil)).ErrorMessage.Should().Contain("Khung 2 chưa có artwork");

        f.Artwork.Add(AssetReference.Create(Guid.NewGuid(), f.WorkspaceId, f.Chapter.Id, page.Id, f.Pencil.Id, 2, null,
            "k2.png", f.ArtistId, panelId: second.Id));
        (await f.Submit(f.ArtistId, pencil)).IsSuccess.Should().BeTrue();
    }

    /// <summary>TASK-74.3: trang không có khung nào theo kịch bản thì không nộp được.</summary>
    [Fact]
    public async Task Submit_Pencil_PageWithoutPanels_IsBlocked()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        f.Panels.RemoveAll(p => p.PageId == f.Pages[0].Id);
        var pencil = f.Cell(f.Pencil, 0);
        await f.Start(pencil, f.ArtistId);

        (await f.Submit(f.ArtistId, pencil)).ErrorMessage.Should().Contain("chưa có khung nào");
    }

    /// <summary>Nộp Pencil: hai khung cùng trang trùng thứ tự đọc thì chặn (thứ tự đọc phải là 1..N không lặp).</summary>
    [Fact]
    public async Task Submit_Pencil_RejectsDuplicateReadingOrderOnPage()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        var second = Panel.Create(f.Pages[0].Id, 2, 1, "{\"x\":0,\"y\":0.5,\"width\":10,\"height\":10}");
        f.Panels.Add(second);
        var pencil = f.Cell(f.Pencil, 0);
        await f.Start(pencil, f.ArtistId);

        (await f.Submit(f.ArtistId, pencil)).ErrorMessage.Should().Contain("trùng thứ tự đọc");

        second.UpdateReadingOrder(2);
        (await f.Submit(f.ArtistId, pencil)).IsSuccess.Should().BeTrue();
    }

    /// <summary>BR-31: Artist tự đặt chữ thì công đoạn Lettering là lớp chữ vector, không bắt tải ảnh như Pencil/Ink.</summary>
    [Fact]
    public async Task Submit_ArtistLetteringCell_DoesNotRequireArtwork_BR31()
    {
        var f = new Fixture();
        (await f.Generate()).IsSuccess.Should().BeTrue();
        var letter = f.Cell(f.Lettering, 0);
        (await f.Assign(false, f.Lot(f.Lettering, f.ArtistId, letter))).IsSuccess.Should().BeTrue();
        letter.Start(prerequisitesApproved: true);
        f.Artwork.RemoveAll(r => r.PipelineStageId == f.Lettering.Id);

        var result = await f.Submit(f.ArtistId, letter);

        (result.ErrorMessage ?? string.Empty).Should().NotContain("artwork");
    }

    /// <summary>BR-06: người làm không tự duyệt; Editor duyệt được và lô hoàn tất.</summary>
    [Fact]
    public async Task Approve_GatedStage_SelfApprovalForbidden_EditorApproves_LotCompletes()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        foreach (var stage in new[] { f.Pencil, f.Ink })
        {
            await f.Start(f.Cell(stage, 0), f.ArtistId);
            await f.Submit(f.ArtistId, f.Cell(stage, 0));
        }
        var color = f.Cell(f.Color, 0);
        await f.Start(color, f.ArtistId);
        (await f.Submit(f.ArtistId, color)).IsSuccess.Should().BeTrue();
        color.Status.Should().Be(StageTaskStatus.Submitted);

        (await f.Approve(color, f.ArtistId)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        // Gate 2 ghép: Lettering của trang chưa nộp thì chưa duyệt được nhánh tranh
        var early = await f.Approve(color, f.EditorId);
        early.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        early.ErrorMessage.Should().Contain("Lettering");
        color.Status.Should().Be(StageTaskStatus.Submitted);
        await f.SubmitLettering(0);
        (await f.Approve(color, f.EditorId)).IsSuccess.Should().BeTrue();

        color.Status.Should().Be(StageTaskStatus.Approved);
        f.Lots.Single(l => l.PipelineStageId == f.Color.Id).Status.Should().Be(StageTaskLotStatus.Completed);
    }

    // ---- Lát cắt 2: yêu cầu sửa, mở lại + Impact Review, bỏ gán ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApproveLetter_WaitsForInkAndColor_ThenFinalPasses(bool colorEnabled)
    {
        var f = new Fixture();
        f.Pencil.UpdateDetails("Pencil", null, WorkspaceRole.Artist, true, 1);
        f.Lettering.UpdateDetails("Lettering", null, WorkspaceRole.Letterer, true, 4);
        f.Color.SetEnabled(colorEnabled);
        if (colorEnabled)
            await f.AssignPageOne();
        else
        {
            (await f.Generate()).IsSuccess.Should().BeTrue();
            (await f.Assign(false, f.Lot(f.Pencil, f.ArtistId, f.Cell(f.Pencil, 0)),
                f.Lot(f.Ink, f.ArtistId, f.Cell(f.Ink, 0)),
                f.Lot(f.Lettering, f.LettererId, f.Cell(f.Lettering, 0)))).IsSuccess.Should().BeTrue();
        }
        var pencil = f.Cell(f.Pencil, 0);
        (await f.Start(pencil, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, pencil)).IsSuccess.Should().BeTrue();
        (await f.Approve(pencil, f.EditorId)).IsSuccess.Should().BeTrue();
        await f.SubmitLettering(0);

        var letter = f.Cell(f.Lettering, 0);
        var ink = f.Cell(f.Ink, 0);
        (await f.Start(ink, f.ArtistId)).IsSuccess.Should().BeTrue();

        (await f.Approve(letter, f.EditorId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "Final chờ đủ Ink/Color và Letter");

        (await f.Submit(f.ArtistId, ink)).IsSuccess.Should().BeTrue();
        if (colorEnabled)
        {
            var color = f.Cell(f.Color, 0);
            (await f.Approve(letter, f.EditorId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "Color chưa nộp");
            (await f.Start(color, f.ArtistId)).IsSuccess.Should().BeTrue();
            (await f.Submit(f.ArtistId, color)).IsSuccess.Should().BeTrue();
        }

        var approved = await f.Approve(letter, f.EditorId);
        approved.IsSuccess.Should().BeTrue(approved.ErrorMessage);
        letter.Status.Should().Be(StageTaskStatus.Approved);
    }

    /// <summary>Q42: Editor đọc cả chương rồi xác nhận duyệt cấp chương, chỉ khi mọi trang đã qua Final.</summary>
    [Fact]
    public async Task ConfirmChapterReview_RequiresAllPagesFinal_AndOnlySeriesEditor()
    {
        var f = new Fixture();
        var colors = await f.SubmitColorBothPages();
        var handler = new ConfirmChapterReviewCommandHandler(f.Db.Object);
        var review = f.Tasks.Single(t => t.PipelineStageId == f.Review.Id);

        (await handler.Handle(new(f.Chapter.Id, f.EditorId), default)).ErrorCode
            .Should().Be(ResultErrorCodes.Conflict, "trang chưa qua Final");
        (await f.Approve(colors[0], f.EditorId)).IsSuccess.Should().BeTrue();
        (await f.Approve(colors[1], f.EditorId)).IsSuccess.Should().BeTrue();

        (await handler.Handle(new(f.Chapter.Id, f.ArtistId), default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        var confirmed = await handler.Handle(new(f.Chapter.Id, f.EditorId), default);

        confirmed.IsSuccess.Should().BeTrue(confirmed.ErrorMessage);
        review.Status.Should().Be(StageTaskStatus.Approved);
        review.ReviewerUserId.Should().Be(f.EditorId);
        (await handler.Handle(new(f.Chapter.Id, f.EditorId), default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    /// <summary>Quyết định 2026-12-10: Producer tự duyệt cả chương khi ô chưa giao ai.</summary>
    [Fact]
    public async Task ConfirmChapterReview_ProducerConfirmsUnassignedReview()
    {
        var f = new Fixture();
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        var colors = await f.SubmitColorBothPages();
        foreach (var c in colors) (await f.Approve(c, f.EditorId)).IsSuccess.Should().BeTrue();

        var confirmed = await new ConfirmChapterReviewCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, f.ProducerId), default);

        confirmed.IsSuccess.Should().BeTrue(confirmed.ErrorMessage);
        var review = f.Tasks.Single(t => t.PipelineStageId == f.Review.Id);
        review.Status.Should().Be(StageTaskStatus.Approved);
        review.ReviewerUserId.Should().Be(f.ProducerId);
    }

    /// <summary>Quyết định 2026-12-10: Producer nhận ô duyệt cả chương cho mình; khi đó Editor không xác nhận thay.</summary>
    [Fact]
    public async Task ChapterReview_ProducerSelfAssigns_OnlyAssigneeConfirms()
    {
        var f = new Fixture();
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        var colors = await f.SubmitColorBothPages();
        foreach (var c in colors) (await f.Approve(c, f.EditorId)).IsSuccess.Should().BeTrue();
        var review = f.Tasks.Single(t => t.PipelineStageId == f.Review.Id);

        var assigned = await f.Assign(false, f.Lot(f.Review, f.ProducerId, review));
        assigned.IsSuccess.Should().BeTrue(assigned.ErrorMessage);

        var handler = new ConfirmChapterReviewCommandHandler(f.Db.Object);
        (await handler.Handle(new(f.Chapter.Id, f.EditorId), default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        var confirmed = await handler.Handle(new(f.Chapter.Id, f.ProducerId), default);
        confirmed.IsSuccess.Should().BeTrue(confirmed.ErrorMessage);
        review.Status.Should().Be(StageTaskStatus.Approved);
    }

    /// <summary>Duyệt Final trả lớp Tranh: chỉ ô Ink (đã tự duyệt) mở lại, Letter giữ bài nộp, không phải nộp lại.</summary>
    [Fact]
    public async Task RequestChanges_ArtworkLayerOnLetterFinal_ReturnsOnlyInk_LetterKeepsSubmission()
    {
        var f = new Fixture();
        f.Pencil.UpdateDetails("Pencil", null, WorkspaceRole.Artist, true, 1);
        f.Lettering.UpdateDetails("Lettering", null, WorkspaceRole.Letterer, true, 4);
        f.Color.SetEnabled(false);
        (await f.Generate()).IsSuccess.Should().BeTrue();
        (await f.Assign(false, f.Lot(f.Pencil, f.ArtistId, f.Cell(f.Pencil, 0)),
            f.Lot(f.Ink, f.ArtistId, f.Cell(f.Ink, 0)),
            f.Lot(f.Lettering, f.LettererId, f.Cell(f.Lettering, 0)))).IsSuccess.Should().BeTrue();
        var pencil = f.Cell(f.Pencil, 0);
        (await f.Start(pencil, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, pencil)).IsSuccess.Should().BeTrue();
        (await f.Approve(pencil, f.EditorId)).IsSuccess.Should().BeTrue();
        var ink = f.Cell(f.Ink, 0);
        (await f.Start(ink, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, ink)).IsSuccess.Should().BeTrue();
        ink.Status.Should().Be(StageTaskStatus.Approved, "Ink không có cổng: nộp là duyệt");
        await f.SubmitLettering(0);
        var letter = f.Cell(f.Lettering, 0);
        var panel = f.Panels.First(p => p.PageId == letter.PageId);

        var result = await RequestChanges(f, letter, new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Artwork, "Nét mực đứt"));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        f.ChangeRequests.Should().ContainSingle().Which.StageTaskId.Should().Be(ink.Id);
        ink.Status.Should().Be(StageTaskStatus.ReworkRequired);
        letter.Status.Should().Be(StageTaskStatus.Submitted, "trả lớp Tranh không bắt Letterer nộp lại");
        f.Notifications.Should().NotContain(n => n.UserId == f.LettererId && n.Type == NotificationType.AssignmentChangesRequested);
        (await f.Approve(letter, f.EditorId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "chờ Ink nộp lại");

        (await f.Start(ink, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, ink)).IsSuccess.Should().BeTrue();
        (await f.Approve(letter, f.EditorId)).IsSuccess.Should().BeTrue();
    }

    private static async Task<(StageTask Pencil, StageTask Ink, StageTask Lettering)> PencilDoneInkAndLetteringStarted(Fixture f)
    {
        await f.AssignPageOne();
        var pencil = f.Cell(f.Pencil, 0);
        await f.Start(pencil, f.ArtistId);
        await f.Submit(f.ArtistId, pencil);
        var ink = f.Cell(f.Ink, 0);
        var lettering = f.Cell(f.Lettering, 0);
        (await f.Start(ink, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Start(lettering, f.LettererId)).IsSuccess.Should().BeTrue();
        return (pencil, ink, lettering);
    }

    [Fact]
    public async Task RequestChanges_BySelfForbidden_ByEditorReturnsToRework_ThenRestartable()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        foreach (var stage in new[] { f.Pencil, f.Ink })
        {
            await f.Start(f.Cell(stage, 0), f.ArtistId);
            await f.Submit(f.ArtistId, f.Cell(stage, 0));
        }
        var color = f.Cell(f.Color, 0);
        await f.Start(color, f.ArtistId);
        await f.Submit(f.ArtistId, color);

        var panel = f.Panels.First(p => p.PageId == color.PageId);
        var handler = new RequestStageTaskChangesCommandHandler(f.Db.Object, f.PageRepo.Object);
        (await handler.Handle(new(f.Chapter.Id, color.Id, f.ArtistId, [new(panel.Id, ChangeRequestLayer.Artwork, "x")]), default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await handler.Handle(new(f.Chapter.Id, color.Id, f.EditorId, [new(panel.Id, ChangeRequestLayer.Artwork, "Màu da lệch")]), default)).IsSuccess.Should().BeTrue();

        color.Status.Should().Be(StageTaskStatus.ReworkRequired);
        (await f.Start(color, f.ArtistId)).IsSuccess.Should().BeTrue();

        // Lịch sử: lần nộp 1 bị từ chối kèm nhận xét; người làm được báo
        var history = f.Submissions.Where(s => s.StageTaskId == color.Id).ToList();
        history.Should().ContainSingle().Which.Should().Match<StageTaskSubmission>(s =>
            s.AttemptNumber == 1 && s.Status == SubmissionStatus.Rejected && s.DecisionComment == "Màu da lệch");
        f.Notifications.Should().Contain(n => n.UserId == f.ArtistId && n.Type == NotificationType.AssignmentChangesRequested);
        (await handler.Handle(new(f.Chapter.Id, color.Id, f.EditorId, [new(panel.Id, ChangeRequestLayer.Artwork, " ")]), default)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    /// <summary>Người cứu viện: chuyển ô đang làm sang người khác trong 1 bước (cần cờ reassign); Producer gia hạn lô.</summary>
    [Fact]
    public async Task Reassign_MovesWorkingCellToHelper_AndLotCanBeExtended()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        var pencil = f.Cell(f.Pencil, 0);
        await f.Start(pencil, f.ArtistId);
        var helper = Guid.NewGuid();
        f.AddMember(helper, WorkspaceRole.Artist);
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        var handler = new AssignStageTaskLotsCommandHandler(f.Db.Object);
        StageTaskLotRequest Lot() => new(f.Pencil.Id, helper, [pencil.Id]);
        var seen = new Dictionary<Guid, uint> { [pencil.Id] = pencil.RowVersion };

        (await handler.Handle(new(f.Chapter.Id, f.ProducerId, [Lot()], false), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict, "không có cờ reassign thì chỉ giao được ô chưa giao");
        (await handler.Handle(new(f.Chapter.Id, f.EditorId, [Lot()], false, true, true, seen), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden, "Editor không đổi người ô đã giao");
        (await handler.Handle(new(f.Chapter.Id, f.ProducerId, [Lot()], false, Reassign: true), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict, "ô đang làm dở cần xác nhận");
        (await handler.Handle(new(f.Chapter.Id, f.ProducerId, [Lot()], false, true, true,
                new Dictionary<Guid, uint> { [pencil.Id] = pencil.RowVersion + 1 }), default))
            .ErrorCode.Should().Be(ResultErrorCodes.StaleData, "ô đã đổi so với lúc xem");
        (await handler.Handle(new(f.Chapter.Id, f.ProducerId, [Lot()], false, true, true, seen), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation, "ASG-11: chuyển ô đang làm dở cần lý do");
        (await handler.Handle(new(f.Chapter.Id, f.ProducerId, [Lot()], false, true, true, seen, HandoverReason.Other, " "), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation, "lý do Khác cần ghi chú");
        pencil.Status.Should().Be(StageTaskStatus.InProgress, "các lần bị từ chối không đổi gì");
        var moved = await handler.Handle(new(f.Chapter.Id, f.ProducerId, [Lot()], false, true, true, seen, HandoverReason.Absent, "Nghỉ ốm"), default);

        moved.IsSuccess.Should().BeTrue(moved.ErrorMessage);
        pencil.Status.Should().Be(StageTaskStatus.Assigned, "người mới bấm Bắt đầu lại");
        pencil.LotId.Should().Be(moved.Value!.Lots.Single().Id);
        f.Notifications.Should().Contain(n => n.UserId == f.ArtistId && n.Type == NotificationType.AssignmentUnassigned
                                              && n.Message.Contains("Nghỉ ốm"));
        f.Notifications.Should().Contain(n => n.UserId == helper && n.Title.Contains("bàn giao"));
        f.AuditLogs.Should().ContainSingle(a => a.Action == "HANDOVER_STAGE_TASKS");

        var due = DateTime.UtcNow.AddDays(3);
        var updated = await new UpdateStageTaskLotCommandHandler(f.Db.Object)
            .Handle(new(f.Chapter.Id, pencil.LotId!.Value, f.ProducerId, "Vẽ gấp", due, false), default);
        updated.Value!.DueDate.Should().Be(due);
        updated.Value.Brief.Should().Be("Vẽ gấp");
    }

    /// <summary>Đổi hạn ô đang làm qua lô mới mà vẫn người cũ: không phải bàn giao, không cần xác nhận/lý do, ô vẫn đang làm.</summary>
    [Fact]
    public async Task Relot_StartedCellToSameHolder_KeepsProgress_WithoutHandover()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        var pencil = f.Cell(f.Pencil, 0);
        await f.Start(pencil, f.ArtistId);
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        var handler = new AssignStageTaskLotsCommandHandler(f.Db.Object);
        var due = DateTime.UtcNow.AddDays(5);

        var check = await handler.Handle(new(f.Chapter.Id, f.ProducerId,
            [new(f.Pencil.Id, f.ArtistId, [pencil.Id], DueDate: due)], true, Reassign: true), default);
        check.Value!.Cells!.Single().Outcome.Should().Be(StageTaskCheckOutcome.Change);

        var result = await handler.Handle(new(f.Chapter.Id, f.ProducerId,
            [new(f.Pencil.Id, f.ArtistId, [pencil.Id], DueDate: due)], false, Reassign: true), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        pencil.Status.Should().Be(StageTaskStatus.InProgress);
        f.LotOf(pencil).DueDate.Should().Be(due);
        f.AuditLogs.Should().NotContain(a => a.Action == "HANDOVER_STAGE_TASKS");
    }

    /// <summary>ASG-08: đổi người ô Cần sửa giữ trạng thái và panel cần sửa; yêu cầu sửa còn mở đi theo sang người mới,
    /// yêu cầu người cũ đã báo sửa về lại Open; yêu cầu đã đóng ở lại.</summary>
    [Fact]
    public async Task Reassign_ReworkCell_KeepsFlaggedPanels_AndMovesOpenChangeRequestsToNewHolder()
    {
        var f = new Fixture();
        var color = (await f.SubmitColorBothPages())[0];
        var panel = f.Panels.First(p => p.PageId == color.PageId);
        (await RequestChanges(f, color,
            new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Artwork, "Màu da lệch"),
            new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Artwork, "Thiếu bóng"))).IsSuccess.Should().BeTrue();
        color.Status.Should().Be(StageTaskStatus.ReworkRequired);
        var flagged = color.FlaggedPanelIds.ToList();
        flagged.Should().NotBeEmpty();
        f.ChangeRequests[0].Resolve("Đã chỉnh màu");
        var closed = ChangeRequest.CreateForStageTask(color.Id, f.Chapter.Id, f.ArtistId, f.EditorId, "Cũ", panelId: panel.Id);
        closed.Resolve(null);
        closed.Verify(f.EditorId);
        f.ChangeRequests.Add(closed);

        var helper = Guid.NewGuid();
        f.AddMember(helper, WorkspaceRole.Artist);
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        var moved = await new AssignStageTaskLotsCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, f.ProducerId,
            [new(f.Color.Id, helper, [color.Id])], false, true, true, new Dictionary<Guid, uint> { [color.Id] = color.RowVersion },
            HandoverReason.Quality), default);

        moved.IsSuccess.Should().BeTrue(moved.ErrorMessage);
        color.Status.Should().Be(StageTaskStatus.ReworkRequired, "người mới nhận đúng việc sửa");
        color.FlaggedPanelIds.Should().BeEquivalentTo(flagged);
        f.ChangeRequests.Where(c => c != closed).Should().OnlyContain(c => c.ResponsibleUserId == helper && c.Status == ChangeRequestStatus.Open);
        closed.ResponsibleUserId.Should().Be(f.ArtistId, "yêu cầu đã đóng giữ lịch sử người cũ");
        (await f.Start(color, helper)).IsSuccess.Should().BeTrue();
    }

    /// <summary>
    /// ASG-11: chạy thử trả kết quả từng ô (ô đang sửa cần xác nhận, ô đã nộp khoá kèm lý do); Editor đổi người ở công đoạn có
    /// cổng duyệt và Producer được báo; "làm lại" thêm phiên bản ảnh mới lấy từ bản đã duyệt của công đoạn trước, bản cũ giữ nguyên.
    /// </summary>
    [Fact]
    public async Task Handover_DryRunReportsPerCell_EditorAtGate_RestartCopiesPreviousStageArt()
    {
        var f = new Fixture();
        var colors = await f.SubmitColorBothPages();
        var panel = f.Panels.First(p => p.PageId == colors[0].PageId);
        (await RequestChanges(f, colors[0], new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Artwork, "Lệch màu"))).IsSuccess.Should().BeTrue();
        var helper = Guid.NewGuid();
        f.AddMember(helper, WorkspaceRole.Artist);
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        var handler = new AssignStageTaskLotsCommandHandler(f.Db.Object);

        var dry = await handler.Handle(new(f.Chapter.Id, f.EditorId, [new(f.Color.Id, helper, [colors[0].Id, colors[1].Id])], true, true), default);
        dry.IsSuccess.Should().BeTrue(dry.ErrorMessage);
        dry.Value!.Cells.Should().BeEquivalentTo(new[]
        {
            new { TaskId = colors[0].Id, Outcome = StageTaskCheckOutcome.NeedsConfirmation },
            new { TaskId = colors[1].Id, Outcome = StageTaskCheckOutcome.Locked },
        }, o => o.ExcludingMissingMembers());
        (await handler.Handle(new(f.Chapter.Id, f.EditorId, [new(f.Pencil.Id, helper, [f.Cell(f.Pencil, 0).Id])], true, true), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden, "Pencil không có cổng duyệt: Editor không đổi người");

        var inkArt = f.Artwork.Single(r => r.PageId == colors[0].PageId && r.PipelineStageId == f.Ink.Id);
        var moved = await handler.Handle(new(f.Chapter.Id, f.EditorId, [new(f.Color.Id, helper, [colors[0].Id])], false, true, true,
            new Dictionary<Guid, uint> { [colors[0].Id] = colors[0].RowVersion }, HandoverReason.Quality, null, HandoverTakeover.Restart), default);

        moved.IsSuccess.Should().BeTrue(moved.ErrorMessage);
        f.LotOf(colors[0]).AssigneeUserId.Should().Be(helper);
        var colorArt = f.Artwork.Where(r => r.PageId == colors[0].PageId && r.PipelineStageId == f.Color.Id).ToList();
        colorArt.Should().HaveCount(2, "bản dở của người cũ vẫn trong lịch sử");
        colorArt.MaxBy(r => r.VersionNumber)!.AssetId.Should().Be(inkArt.AssetId);
        f.Notifications.Should().Contain(n => n.UserId == f.ProducerId && n.Title.Contains("Editor vừa đổi người"));
        f.AuditLogs.Should().ContainSingle(a => a.Action == "HANDOVER_STAGE_TASKS" && a.ChangesJson!.Contains("\"ByEditor\":true"));
    }

    /// <summary>Lát cắt 3: rút bài khi chưa ai duyệt, khoá duyệt chống Editor dẫm nhau, lưới trả nhận xét lần sửa gần nhất.</summary>
    [Fact]
    public async Task Withdraw_ClaimReview_AndGridShowsLastDecisionComment()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        foreach (var stage in new[] { f.Pencil, f.Ink })
        {
            await f.Start(f.Cell(stage, 0), f.ArtistId);
            await f.Submit(f.ArtistId, f.Cell(stage, 0));
        }
        var color = f.Cell(f.Color, 0);
        await f.Start(color, f.ArtistId);
        await f.Submit(f.ArtistId, color);
        var withdraw = new WithdrawStageTaskCommandHandler(f.Db.Object);
        var claim = new ClaimStageTaskReviewCommandHandler(f.Db.Object);

        (await withdraw.Handle(new(f.Chapter.Id, color.Id, f.EditorId), default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await withdraw.Handle(new(f.Chapter.Id, color.Id, f.ArtistId), default)).IsSuccess.Should().BeTrue();
        color.Status.Should().Be(StageTaskStatus.InProgress);
        f.Submissions.Single(s => s.StageTaskId == color.Id).Status.Should().Be(SubmissionStatus.Superseded);

        await f.Submit(f.ArtistId, color);
        (await claim.Handle(new(f.Chapter.Id, color.Id, f.ArtistId, Open: true), default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await claim.Handle(new(f.Chapter.Id, color.Id, f.EditorId, Open: true), default)).IsSuccess.Should().BeTrue();
        color.Status.Should().Be(StageTaskStatus.UnderReview);
        (await withdraw.Handle(new(f.Chapter.Id, color.Id, f.ArtistId), default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await claim.Handle(new(f.Chapter.Id, color.Id, f.EditorId, Open: false), default)).IsSuccess.Should().BeTrue();
        color.Status.Should().Be(StageTaskStatus.Submitted);

        var panel = f.Panels.First(p => p.PageId == color.PageId);
        var changed = await new RequestStageTaskChangesCommandHandler(f.Db.Object, f.PageRepo.Object).Handle(new(f.Chapter.Id, color.Id, f.EditorId, [new(panel.Id, ChangeRequestLayer.Artwork, "Màu da lệch")]), default);
        changed.Value!.LastDecisionComment.Should().Be("Màu da lệch"); // DTO trả về đã có sẵn, FE khỏi tải lại lưới
        changed.Value.AttemptCount.Should().Be(2);
        var grid = await new GetChapterTaskGridQueryHandler(f.Db.Object).Handle(new GetChapterTaskGridQuery(f.Chapter.Id), default);
        var cell = grid.Value!.Tasks.Single(t => t.Id == color.Id);
        cell.LastDecisionComment.Should().Be("Màu da lệch");
        cell.AttemptCount.Should().Be(2);
    }

    /// <summary>Trang 1: Pencil, Ink xong; Color nộp (có cổng) và Lettering nộp để Gate 2 ghép duyệt được Color.</summary>
    private static async Task<StageTask> SubmitColorPageOne(Fixture f)
    {
        await f.AssignPageOne();
        foreach (var stage in new[] { f.Pencil, f.Ink, f.Color })
        {
            (await f.Start(f.Cell(stage, 0), f.ArtistId)).IsSuccess.Should().BeTrue();
            (await f.Submit(f.ArtistId, f.Cell(stage, 0))).IsSuccess.Should().BeTrue();
        }
        await f.SubmitLettering(0);
        return f.Cell(f.Color, 0);
    }

    [Fact]
    public async Task ElementWritesByEveryRoleRespectPendingReview()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        var writer = Guid.NewGuid();
        f.AddMember(writer, WorkspaceRole.Writer);
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        var users = new[] { f.ProducerId, writer, f.EditorId, f.ArtistId };
        var page = f.Pages[0];
        f.PageRepo.Setup(p => p.GetAsync(page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(page);
        var handler = new AddElementCommandHandler(f.PageRepo.Object, f.Db.Object);
        Task<Result<AddElementResponse>> Write(Guid user) =>
            handler.Handle(new(page.Id, "ARTWORK", 0, 0, 20, 20, 1, null, null, user), default);
        var cell = f.Cell(f.Pencil, 0);
        await f.Start(cell, f.ArtistId);
        foreach (var user in users) (await Write(user)).IsSuccess.Should().BeTrue();
        cell.Submit(Guid.NewGuid(), isApprovalGate: true);
        foreach (var status in new[] { StageTaskStatus.Submitted, StageTaskStatus.UnderReview })
        {
            if (status == StageTaskStatus.UnderReview) cell.OpenReview(f.EditorId);
            foreach (var user in users)
            {
                var denied = await Write(user);
                denied.ErrorCode.Should().Be(ResultErrorCodes.PageAwaitingReview);
                denied.ErrorMessage.Should().Be("Trang đang chờ duyệt. Trả trang về trước khi sửa.");
            }
        }
    }

    [Fact]
    public async Task Approve_RequiresViewedSubmissionAndAuditsExplicitCanvasOverride()
    {
        var f = new Fixture();
        var task = await SubmitColorPageOne(f);
        var handler = new ApproveStageTaskCommandHandler(f.Db.Object, f.PageRepo.Object);
        var command = new ApproveStageTaskCommand(f.Chapter.Id, task.Id, f.EditorId, task.CurrentSubmissionId!.Value);
        (await handler.Handle(command with { SubmissionId = Guid.Empty }, default)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        f.PageRepo.Setup(p => p.GetStreamVersionsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<Guid> ids, CancellationToken _) => ids.ToDictionary(id => id, _ => 8L));

        var conflict = await handler.Handle(command, default);
        conflict.ErrorCode.Should().Be(ResultErrorCodes.SubmissionCanvasChanged);
        conflict.ErrorDetails.Should().BeEquivalentTo(new { changedPages = new[] { new ChangedCanvasPage(task.PageId!.Value, 1, 7, 8) } });
        task.Status.Should().Be(StageTaskStatus.Submitted);
        (await handler.Handle(command with { AcceptCurrentCanvas = true }, default)).IsSuccess.Should().BeTrue();
        task.Status.Should().Be(StageTaskStatus.Approved);
        f.AuditLogs.Should().ContainSingle(a => a.Action == "APPROVE_CURRENT_CANVAS" && a.EntityId == task.Id.ToString()
            && a.UserId == f.EditorId && a.ChangesJson!.Contains(task.PageId.Value.ToString()));
    }

    private static void UploadNewVersion(Fixture f, StageTask cell)
    {
        var next = f.Artwork.Where(r => r.PageId == cell.PageId && r.PipelineStageId == cell.PipelineStageId).Max(r => r.VersionNumber) + 1;
        var r = AssetReference.Create(Guid.NewGuid(), f.WorkspaceId, f.Chapter.Id, cell.PageId!.Value, cell.PipelineStageId, next,
            null, "art-v2.png", f.ArtistId);
        r.CreatedAt = DateTime.UtcNow.AddYears(1);
        f.Artwork.Add(r);
    }

    /// <summary>
    /// TASK-38 / BR-27 (chốt 2026-12-03): Artist nộp bản mới khi ô còn chờ duyệt, không cần rút bài. Bản cũ giữ trong lịch sử ở
    /// Superseded; duyệt bản cũ (lẻ hay nhiều ô) → 409; Editor duyệt bản mới nhất.
    /// </summary>
    [Fact]
    public async Task Resubmit_WhileSubmitted_SupersedesOldVersion_AndOnlyNewestCanBeApproved()
    {
        var f = new Fixture();
        var color = await SubmitColorPageOne(f);
        var old = f.Submissions.Single(s => s.StageTaskId == color.Id);

        var unchanged = await f.Submit(f.ArtistId, color);
        unchanged.ErrorCode.Should().Be(ResultErrorCodes.Conflict, "chưa tải gì mới thì không có bản mới để nộp");
        old.Status.Should().Be(SubmissionStatus.Pending);

        UploadNewVersion(f, color);
        var resubmit = await f.Submit(f.ArtistId, color);

        resubmit.IsSuccess.Should().BeTrue(resubmit.ErrorMessage);
        resubmit.Value!.Single().CurrentSubmissionId.Should().NotBe(old.Id);
        color.Status.Should().Be(StageTaskStatus.Submitted);
        var newest = f.Submissions.Single(s => s.StageTaskId == color.Id && s.Id != old.Id);
        newest.AttemptNumber.Should().Be(2);
        newest.Status.Should().Be(SubmissionStatus.Pending);
        color.CurrentSubmissionId.Should().Be(newest.Id);
        old.Status.Should().Be(SubmissionStatus.Superseded, "bản cũ giữ trong lịch sử (append-only), không xoá");

        var history = await new GetStageTaskSubmissionsQueryHandler(f.Db.Object).Handle(new(f.Chapter.Id, color.Id), default);
        history.Value!.Select(s => s.Status).Should().Equal("Pending", "Superseded");

        var queue = await new GetTaskGridReviewQueueQueryHandler(f.Db.Object)
            .Handle(new GetTaskGridReviewQueueQuery(f.WorkspaceId), default);
        queue.Value!.Where(q => q.TaskId == color.Id).Should().ContainSingle("bản cũ không thành một mục chờ duyệt riêng");

        var approveOld = await new ApproveStageTaskCommandHandler(f.Db.Object, f.PageRepo.Object)
            .Handle(new ApproveStageTaskCommand(f.Chapter.Id, color.Id, f.EditorId, old.Id), default);
        approveOld.ErrorCode.Should().Be(ResultErrorCodes.StaleData);
        approveOld.ErrorMessage.Should().Be(TaskGridRules.StaleSubmissionMessage);
        var approveManyOld = await new PanelForge.Application.Features.TaskGrid.Commands.ApproveStageTasks.ApproveStageTasksCommandHandler(f.Db.Object, f.PageRepo.Object)
            .Handle(new(f.Chapter.Id, [color.Id], f.EditorId, [old.Id]), default);
        approveManyOld.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        color.Status.Should().Be(StageTaskStatus.Submitted);
        old.Status.Should().Be(SubmissionStatus.Superseded);

        var approve = await new ApproveStageTaskCommandHandler(f.Db.Object, f.PageRepo.Object)
            .Handle(new ApproveStageTaskCommand(f.Chapter.Id, color.Id, f.EditorId, newest.Id), default);
        approve.IsSuccess.Should().BeTrue(approve.ErrorMessage);
        color.Status.Should().Be(StageTaskStatus.Approved);
        newest.Status.Should().Be(SubmissionStatus.Approved);
        old.Status.Should().Be(SubmissionStatus.Superseded);
    }

    /// <summary>Plan 41 SWS-D4: người đang giữ việc chữ ở Series không mở duyệt được, 409 WORK_CONFLICT, ô giữ nguyên.</summary>
    [Fact]
    public async Task ClaimStageTaskReview_ByLetterer_Returns409()
    {
        var f = new Fixture();
        var color = await SubmitColorPageOne(f);

        var result = await new ClaimStageTaskReviewCommandHandler(f.Db.Object)
            .Handle(new(f.Chapter.Id, color.Id, f.LettererId, Open: true), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.WorkConflict);
        color.Status.Should().Be(StageTaskStatus.Submitted);
        f.SeriesWorkSlots.Should().NotContain(s => s.UserId == f.LettererId && s.WorkType == WorkType.Review);
    }

    private static async Task<StageTask> ColorUnderReviewByEditor(Fixture f)
    {
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        var color = await SubmitColorPageOne(f);
        (await new ClaimStageTaskReviewCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, color.Id, f.EditorId, Open: true), default))
            .IsSuccess.Should().BeTrue();
        return color;
    }

    /// <summary>Plan 43 A6: Producer gỡ khoá của người khác mà thiếu lý do (hoặc dưới 10 ký tự) → 400, ô giữ khoá.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("  ngắn  ")]
    public async Task ProducerReleasesOthersLock_WithoutReason_Is400(string? reason)
    {
        var f = new Fixture();
        var color = await ColorUnderReviewByEditor(f);

        var result = await new ClaimStageTaskReviewCommandHandler(f.Db.Object)
            .Handle(new(f.Chapter.Id, color.Id, f.ProducerId, Open: false, Reason: reason), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        result.ErrorMessage.Should().Be("Ghi lý do để thu hồi khoá.");
        color.Status.Should().Be(StageTaskStatus.UnderReview);
        f.AuditLogs.Should().NotContain(a => a.Action == "REVIEW_LOCK_RELEASED");
    }

    /// <summary>Plan 43 A6: có lý do thì nhả khoá, ghi AuditLog và báo người giữ khoá cũ (C-09).</summary>
    [Fact]
    public async Task ProducerReleasesOthersLock_WithReason_NotifiesHolder()
    {
        var f = new Fixture();
        var color = await ColorUnderReviewByEditor(f);
        f.Notifications.Clear();

        var result = await new ClaimStageTaskReviewCommandHandler(f.Db.Object)
            .Handle(new(f.Chapter.Id, color.Id, f.ProducerId, Open: false, Reason: "Lan nghỉ ốm cả tuần"), default);

        result.IsSuccess.Should().BeTrue();
        color.Status.Should().Be(StageTaskStatus.Submitted);
        f.Notifications.Should().ContainSingle(n => n.UserId == f.EditorId)
            .Which.Title.Should().EndWith("thu hồi khoá trang 1: Lan nghỉ ốm cả tuần");
        f.AuditLogs.Should().ContainSingle(a => a.Action == "REVIEW_LOCK_RELEASED" && a.EntityId == color.Id.ToString()
            && a.UserId == f.ProducerId && a.Details == "Lan nghỉ ốm cả tuần");
    }

    /// <summary>Plan 43 A6: người đang giữ khoá tự nhả thì không cần lý do, không báo ai.</summary>
    [Fact]
    public async Task HolderReleasesOwnLock_NoReasonNeeded()
    {
        var f = new Fixture();
        var color = await ColorUnderReviewByEditor(f);
        f.Notifications.Clear();

        var result = await new ClaimStageTaskReviewCommandHandler(f.Db.Object)
            .Handle(new(f.Chapter.Id, color.Id, f.EditorId, Open: false), default);

        result.IsSuccess.Should().BeTrue();
        color.Status.Should().Be(StageTaskStatus.Submitted);
        f.Notifications.Should().BeEmpty();
        f.AuditLogs.Should().NotContain(a => a.Action == "REVIEW_LOCK_RELEASED");
    }

    /// <summary>Plan 41 SWS-D4: giao lô Duyệt cho người đang giữ Vẽ bị chặn cả lần giao.</summary>
    [Fact]
    public async Task AssignStageTaskLots_ReviewToArtist_Returns409WorkConflict()
    {
        var f = new Fixture();
        await f.Generate();

        var chapterReview = f.Tasks.Single(t => t.PipelineStageId == f.Review.Id && t.PageId == null);
        var result = await f.Assign(false, f.Lot(f.Review, f.ArtistId, chapterReview));

        result.ErrorCode.Should().Be(ResultErrorCodes.WorkConflict);
        f.Lots.Should().BeEmpty();
    }

    /// <summary>TASK-38: Editor đã mở duyệt (UnderReview) thì Artist không nộp bản mới được, 409 kèm lý do; bản đang chờ giữ nguyên.</summary>
    [Fact]
    public async Task Resubmit_FromUnderReview_IsConflict_AndKeepsPendingVersion()
    {
        var f = new Fixture();
        var color = await SubmitColorPageOne(f);
        var pending = f.Submissions.Single(s => s.StageTaskId == color.Id);
        (await new ClaimStageTaskReviewCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, color.Id, f.EditorId, Open: true), default))
            .IsSuccess.Should().BeTrue();
        UploadNewVersion(f, color);

        var resubmit = await f.Submit(f.ArtistId, color);

        resubmit.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        resubmit.ErrorMessage.Should().Be(StageTask.ResubmitUnderReviewMessage);
        color.Status.Should().Be(StageTaskStatus.UnderReview);
        color.CurrentSubmissionId.Should().Be(pending.Id);
        f.Submissions.Where(s => s.StageTaskId == color.Id).Should().ContainSingle().Which.Status.Should().Be(SubmissionStatus.Pending);
    }

    /// <summary>TASK-38: Rút bài vẫn chạy sau khi đã nộp bản mới; lần nộp sau đó là AttemptNumber kế tiếp.</summary>
    [Fact]
    public async Task Withdraw_AfterResubmit_StillWorks()
    {
        var f = new Fixture();
        var color = await SubmitColorPageOne(f);
        UploadNewVersion(f, color);
        (await f.Submit(f.ArtistId, color)).IsSuccess.Should().BeTrue();

        var withdraw = await new WithdrawStageTaskCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, color.Id, f.ArtistId), default);

        withdraw.IsSuccess.Should().BeTrue(withdraw.ErrorMessage);
        color.Status.Should().Be(StageTaskStatus.InProgress);
        f.Submissions.Where(s => s.StageTaskId == color.Id).Should().OnlyContain(s => s.Status == SubmissionStatus.Superseded)
            .And.HaveCount(2);
        (await f.Submit(f.ArtistId, color)).IsSuccess.Should().BeTrue();
        f.Submissions.Where(s => s.StageTaskId == color.Id).Max(s => s.AttemptNumber).Should().Be(3);
    }

    /// <summary>Mở lại Pencil: Ink và Lettering (đã bắt đầu, cả hai nhánh) bị gắn cờ; Color chưa bắt đầu thì không.</summary>
    [Fact]
    public async Task Reopen_MarksStartedDownstreamOnBothTracks_ImpactReviewNeedsReapprovedPrerequisite()
    {
        var f = new Fixture();
        var (pencil, ink, lettering) = await PencilDoneInkAndLetteringStarted(f);
        var otherPageInk = f.Cell(f.Ink, 1);

        var reopen = await new ReopenStageTaskCommandHandler(f.Db.Object)
            .Handle(new(f.Chapter.Id, pencil.Id, f.ProducerId, "Sai bố cục"), default);

        reopen.IsSuccess.Should().BeTrue(reopen.ErrorMessage);
        reopen.Value!.OutdatedTaskIds.Should().BeEquivalentTo([ink.Id, lettering.Id]);
        pencil.Status.Should().Be(StageTaskStatus.ReworkRequired);
        ink.IsInputOutdated.Should().BeTrue();
        ink.OutdatedReason.Should().Contain("Pencil").And.Contain("Sai bố cục");
        f.Cell(f.Color, 0).IsInputOutdated.Should().BeFalse();
        otherPageInk.IsInputOutdated.Should().BeFalse();
        (await f.Submit(f.ArtistId, ink)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        var resolve = new ResolveStageTaskImpactCommandHandler(f.Db.Object);
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        (await resolve.Handle(new(f.Chapter.Id, ink.Id, f.EditorId, Keep: true), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden, "ASG-12: Ink không có cổng duyệt nên Editor không quyết");
        (await resolve.Handle(new(f.Chapter.Id, ink.Id, f.ProducerId, Keep: true), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        await f.Start(pencil, f.ArtistId);
        await f.Submit(f.ArtistId, pencil);

        (await resolve.Handle(new(f.Chapter.Id, ink.Id, f.ProducerId, Keep: true), default)).IsSuccess.Should().BeTrue();
        ink.Status.Should().Be(StageTaskStatus.InProgress);
        (await resolve.Handle(new(f.Chapter.Id, lettering.Id, f.ProducerId, Keep: false), default)).IsSuccess.Should().BeTrue();
        lettering.Status.Should().Be(StageTaskStatus.ReworkRequired);
        lettering.IsInputOutdated.Should().BeFalse();
    }

    private static Task<Result<PanelForge.Application.Features.Panels.Models.PanelDto>> MovePanel(Fixture f, Panel panel, Guid userId, string box) =>
        new UpdatePanelCoordinatesCommandHandler(f.Db.Object).Handle(new(panel.Id, userId, box), default);

    /// <summary>ASG-04: Producer dời khung sau khi Pencil đã duyệt → Ink, Lettering đang làm trên khung cũ phải qua Impact Review.</summary>
    [Fact]
    public async Task MovePanel_AfterPencilApproved_MarksStartedDownstreamCellsOfThatPage()
    {
        var f = new Fixture();
        var (pencil, ink, lettering) = await PencilDoneInkAndLetteringStarted(f);
        var panel = f.Panels.Single(p => p.PageId == pencil.PageId);
        f.Notifications.Clear();

        var moved = await MovePanel(f, panel, f.ProducerId, """{"x":5,"y":0,"width":10,"height":10}""");

        moved.IsSuccess.Should().BeTrue(moved.ErrorMessage);
        foreach (var cell in new[] { ink, lettering })
        {
            cell.IsInputOutdated.Should().BeTrue();
            cell.OutdatedReason.Should().Contain("Pencil");
            cell.FlaggedPanelIds.Should().Equal(panel.Id);
        }
        pencil.IsInputOutdated.Should().BeFalse();
        f.Cell(f.Color, 0).IsInputOutdated.Should().BeFalse("Color chưa bắt đầu");
        f.Cell(f.Ink, 1).IsInputOutdated.Should().BeFalse("trang khác");
        f.Notifications.Select(n => n.UserId).Should().BeEquivalentTo([f.ArtistId, f.LettererId]);

        await MovePanel(f, panel, f.ProducerId, """{"x":6,"y":0,"width":10,"height":10}""");
        f.Notifications.Should().HaveCount(2, "ô đã mang cờ thì không báo lặp");
    }

    [Fact]
    public async Task MovePanel_SameCoordinatesInOtherJsonForm_DoesNotMarkDownstream()
    {
        var f = new Fixture();
        var (pencil, ink, lettering) = await PencilDoneInkAndLetteringStarted(f);

        await MovePanel(f, f.Panels.Single(p => p.PageId == pencil.PageId), f.ProducerId,
            """{ "height": 10.0, "width": 10, "y": 0, "x": 0, "borderless": false }""");

        ink.IsInputOutdated.Should().BeFalse();
        lettering.IsInputOutdated.Should().BeFalse();
    }

    /// <summary>BR-27.1: Pencil đang mở lại thì nhánh chữ vẫn làm tiếp; Artist dời khung lúc này là việc bình thường của Pencil.</summary>
    [Fact]
    public async Task MovePanel_WhilePencilIsReopened_DoesNotMarkDownstream()
    {
        var f = new Fixture();
        var (pencil, _, lettering) = await PencilDoneInkAndLetteringStarted(f);
        (await Rollback(f, pencil, f.EditorId)).IsSuccess.Should().BeTrue();

        var moved = await MovePanel(f, f.Panels.Single(p => p.PageId == pencil.PageId), f.ArtistId,
            """{"x":5,"y":0,"width":10,"height":10}""");

        moved.IsSuccess.Should().BeTrue(moved.ErrorMessage);
        lettering.IsInputOutdated.Should().BeFalse();
    }

    /// <summary>
    /// ASG-12: người trả sửa chọn hạn sửa, lưu trên từng yêu cầu sửa (lưới trả hạn sớm nhất của yêu cầu còn mở); hạn trong quá khứ
    /// bị từ chối. Editor quyết Impact Review ở công đoạn có cổng duyệt; Producer được báo và nhật ký ghi ai quyết.
    /// </summary>
    [Fact]
    public async Task ReworkDueOnChangeRequests_AndEditorResolvesImpactAtGate()
    {
        var f = new Fixture();
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        var colors = await f.SubmitColorBothPages();
        var panel = f.Panels.First(p => p.PageId == colors[1].PageId);
        var handler = new RequestStageTaskChangesCommandHandler(f.Db.Object, f.PageRepo.Object);
        StageTaskChangeItemRequest[] items = [new(panel.Id, ChangeRequestLayer.Artwork, "Lệch màu")];

        (await handler.Handle(new(f.Chapter.Id, colors[1].Id, f.EditorId, items, ReworkDueDate: DateTime.UtcNow.AddDays(-1)), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        var due = DateTime.UtcNow.AddDays(2);
        (await handler.Handle(new(f.Chapter.Id, colors[1].Id, f.EditorId, items, ReworkDueDate: due), default)).IsSuccess.Should().BeTrue();
        f.ChangeRequests.Should().ContainSingle().Which.DueDate.Should().Be(due);
        f.LotOf(colors[1]).DueDate.Should().NotBe(due, "hạn sửa không đổi hạn lô");
        var grid = await new GetChapterTaskGridQueryHandler(f.Db.Object).Handle(new(f.Chapter.Id), default);
        grid.Value!.Tasks.Single(t => t.Id == colors[1].Id).Should().Match<StageTaskDto>(t =>
            t.ReworkDueDate == due && t.OpenChangeRequestCount == 1 && t.ReworkRound == 1);

        // Mở lại Ink trang 1 → Color trang 1 (đã nộp) mang cờ lỗi thời; Ink làm lại xong thì Editor quyết được
        var ink = f.Cell(f.Ink, 0);
        (await new ReopenStageTaskCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, ink.Id, f.ProducerId, "Nét sai"), default))
            .IsSuccess.Should().BeTrue();
        colors[0].IsInputOutdated.Should().BeTrue();
        await f.Start(ink, f.ArtistId);
        await f.Submit(f.ArtistId, ink);
        f.Notifications.Clear();

        var resolved = await new ResolveStageTaskImpactCommandHandler(f.Db.Object)
            .Handle(new(f.Chapter.Id, colors[0].Id, f.EditorId, Keep: false), default);

        resolved.IsSuccess.Should().BeTrue(resolved.ErrorMessage);
        colors[0].Status.Should().Be(StageTaskStatus.ReworkRequired);
        f.Notifications.Should().Contain(n => n.UserId == f.ProducerId && n.Title.Contains("Editor xử lý Impact Review"));
        f.AuditLogs.Should().ContainSingle(a => a.Action == "RESOLVE_IMPACT_REVIEW" && a.ChangesJson!.Contains("\"ByEditor\":true"));
    }

    [Fact]
    public async Task RequestChanges_WithoutReworkDue_DefaultsToTwoDays()
    {
        var f = new Fixture();
        var colors = await f.SubmitColorBothPages();
        var panel = f.Panels.First(p => p.PageId == colors[0].PageId);

        (await new RequestStageTaskChangesCommandHandler(f.Db.Object, f.PageRepo.Object)
            .Handle(new(f.Chapter.Id, colors[0].Id, f.EditorId, [new(panel.Id, ChangeRequestLayer.Artwork, "Thiếu bóng")]), default))
            .IsSuccess.Should().BeTrue();

        f.ChangeRequests.Should().ContainSingle().Which.DueDate.Should().BeCloseTo(
            DateTime.UtcNow.AddDays(RequestStageTaskChangesCommandHandler.DefaultReworkDays), TimeSpan.FromMinutes(1));
    }

    // ---- BR-27.1 mở lại Pencil đã duyệt (TASK-74.1: chỉ Editor/Producer) ----

    private static Task<Result<ReopenStageTaskResultDto>> Rollback(Fixture f, StageTask cell, Guid userId, string reason = "Sai phối cảnh") =>
        new RollbackToPencilCommandHandler(f.Db.Object, f.PageRepo.Object).Handle(new(f.Chapter.Id, cell.Id, userId, reason), default);

    [Fact]
    public async Task RollbackToPencil_EditorReopensApprovedPencil_InkWaitsAgain_LetteringKeepsWorking_ArtistAndLettererNotified()
    {
        var f = new Fixture();
        var (pencil, ink, lettering) = await PencilDoneInkAndLetteringStarted(f);

        var result = await Rollback(f, pencil, f.EditorId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        pencil.Status.Should().Be(StageTaskStatus.ReworkRequired);
        ink.Status.Should().Be(StageTaskStatus.Assigned, "ô Ink của chính Artist quay về chờ, không cần Impact Review");
        ink.IsInputOutdated.Should().BeFalse();
        lettering.Status.Should().Be(StageTaskStatus.InProgress, "vị trí bóng thoại độc lập, nhánh chữ không bị chặn");
        lettering.IsInputOutdated.Should().BeFalse();
        f.Notifications.Should().Contain(n => n.UserId == f.LettererId && n.Title == "Kiểm tra lại vị trí bóng thoại");
        f.Notifications.Should().Contain(n => n.UserId == f.ArtistId && n.Message.Contains("Editor mở lại") && n.Message.Contains("Sai phối cảnh"));
        f.AuditLogs.Should().ContainSingle(a => a.Action == "PENCIL_REOPENED" && a.EntityId == pencil.Id.ToString() && a.UserId == f.EditorId
                                                && a.Details == "Sai phối cảnh");

        (await f.Start(ink, f.ArtistId)).IsSuccess.Should().BeFalse("Pencil chưa nộp lại");
        (await f.Start(pencil, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, pencil)).IsSuccess.Should().BeTrue();
        (await f.Start(ink, f.ArtistId)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task RollbackToPencil_OnlyEditorOrProducer_OnlyFirstStage_AndNeedsReason()
    {
        var f = new Fixture();
        var (pencil, ink, _) = await PencilDoneInkAndLetteringStarted(f);

        var artist = await Rollback(f, pencil, f.ArtistId);
        artist.ErrorCode.Should().Be(ResultErrorCodes.Forbidden, "Pencil đã duyệt: Artist không tự mở lại, chỉ rút bài khi còn chờ duyệt");
        artist.ErrorMessage.Should().Be(RollbackToPencilCommandHandler.ArtistMessage);
        (await Rollback(f, pencil, f.LettererId)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await Rollback(f, ink, f.EditorId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await Rollback(f, pencil, f.EditorId, " ")).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        pencil.Status.Should().Be(StageTaskStatus.Approved);
        f.AuditLogs.Should().NotContain(a => a.Action == "PENCIL_REOPENED");

        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        (await Rollback(f, pencil, f.ProducerId)).IsSuccess.Should().BeTrue();
        pencil.Status.Should().Be(StageTaskStatus.ReworkRequired);
        f.Notifications.Should().Contain(n => n.UserId == f.ArtistId && n.Message.Contains("Producer mở lại"));
    }

    [Fact]
    public async Task RollbackToPencil_PageUnderReviewOrApprovedAtGate2_IsConflict()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        foreach (var stage in new[] { f.Pencil, f.Ink, f.Color })
        {
            await f.Start(f.Cell(stage, 0), f.ArtistId);
            await f.Submit(f.ArtistId, f.Cell(stage, 0));
        }
        var color = f.Cell(f.Color, 0);
        color.OpenReview(f.EditorId);

        (await Rollback(f, f.Cell(f.Pencil, 0), f.EditorId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        f.Cell(f.Pencil, 0).Status.Should().Be(StageTaskStatus.Approved);
    }

    private static Task<Result<BalloonCheckAckDto>> AckBalloons(Fixture f, int pageIndex, Guid userId) =>
        new AcknowledgeBalloonCheckCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, f.Pages[pageIndex].Id, userId), default);

    /// <summary>ART-06: quay lại Pencil bật cờ Check Balloon Fit trên khung có bóng; người làm chữ phải xác nhận trước khi nộp.</summary>
    [Fact]
    public async Task RollbackToPencil_FlagsPanelsWithBalloons_BlocksLetteringSubmitUntilAcknowledged()
    {
        var f = new Fixture();
        var (pencil, _, lettering) = await PencilDoneInkAndLetteringStarted(f);
        var page = f.Pages[0];
        var panel = f.Panels.Single(p => p.PageId == page.Id);
        page.AddElement("SPEECH_BALLOON", 10, 10, 100, 60, 1, f.LettererId, content: "Hi", panelId: panel.Id);
        f.PageRepo.Setup(r => r.GetAsync(page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(page);

        (await Rollback(f, pencil, f.EditorId)).IsSuccess.Should().BeTrue();
        panel.BalloonCheckRequestedAt.Should().NotBeNull();
        f.Panels.Single(p => p.PageId == f.Pages[1].Id).BalloonCheckRequestedAt.Should().BeNull("trang khác không đổi");

        (await f.Submit(f.LettererId, lettering)).ErrorMessage.Should().Contain("Check Balloon Fit");
        (await AckBalloons(f, 0, f.EditorId)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await AckBalloons(f, 0, f.LettererId)).Value!.Cleared.Should().Be(1);
        panel.BalloonCheckRequestedAt.Should().BeNull();
    }

    [Fact]
    public async Task Approve_PageWithPendingBalloonCheck_IsConflict_UntilAcknowledged()
    {
        var f = new Fixture();
        var color = await f.SubmitColorBothPages();
        f.Panels.Single(p => p.PageId == f.Pages[0].Id).RequestBalloonCheck();
        var approve = new ApproveStageTaskCommandHandler(f.Db.Object, f.PageRepo.Object);

        var blocked = await approve.Handle(new(f.Chapter.Id, color[0].Id, f.EditorId, color[0].CurrentSubmissionId!.Value), default);
        blocked.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        blocked.ErrorMessage.Should().Contain("Check Balloon Fit");

        (await AckBalloons(f, 0, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await approve.Handle(new(f.Chapter.Id, color[0].Id, f.EditorId, color[0].CurrentSubmissionId!.Value), default)).IsSuccess.Should().BeTrue();
    }

    /// <summary>Q27/REV-09: mở lại chỉ cho Panel lỗi; ô hạ nguồn cùng trang chỉ cần xem lại đúng Panel đó.</summary>
    [Fact]
    public async Task Reopen_WithPanels_FlagsThosePanels_OnCellAndSamePageDownstream()
    {
        var f = new Fixture();
        var (pencil, ink, _) = await PencilDoneInkAndLetteringStarted(f);
        var panel = f.Panels.Single(p => p.PageId == pencil.PageId);

        var reopen = await new ReopenStageTaskCommandHandler(f.Db.Object)
            .Handle(new(f.Chapter.Id, pencil.Id, f.EditorId, "Tóc sai màu", [panel.Id]), default);

        reopen.IsSuccess.Should().BeTrue(reopen.ErrorMessage);
        pencil.FlaggedPanelIds.Should().Equal(panel.Id);
        ink.FlaggedPanelIds.Should().Equal(panel.Id);
    }

    /// <summary>TASK-16.13 AC#1: vùng khoanh khi mở lại đi theo ChangeRequest của ô, người làm thấy đúng vùng như khi bị trả sửa.</summary>
    [Fact]
    public async Task Reopen_WithMarkedRegion_CreatesChangeRequestForHolder_AndScopesPanels()
    {
        var f = new Fixture();
        var (pencil, _, _) = await PencilDoneInkAndLetteringStarted(f);
        var panel = f.Panels.Single(p => p.PageId == pencil.PageId);
        var item = new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Artwork, "Tay trái lệch", new RegionCoordinateDto(0.1, 0.2, 0.3, 0.25));

        var reopen = await new ReopenStageTaskCommandHandler(f.Db.Object)
            .Handle(new(f.Chapter.Id, pencil.Id, f.EditorId, "Sửa tay", Items: [item]), default);

        reopen.IsSuccess.Should().BeTrue(reopen.ErrorMessage);
        pencil.FlaggedPanelIds.Should().Equal(panel.Id);
        var cr = f.ChangeRequests.Should().ContainSingle().Subject;
        cr.StageTaskId.Should().Be(pencil.Id);
        cr.PanelId.Should().Be(panel.Id);
        cr.ResponsibleUserId.Should().Be(f.ArtistId);
        cr.RegionJson.Should().Be("{\"x\":0.1,\"y\":0.2,\"w\":0.3,\"h\":0.25}");
    }

    [Fact]
    public async Task Reopen_WithRegionOutsidePage_IsValidationError()
    {
        var f = new Fixture();
        var (pencil, _, _) = await PencilDoneInkAndLetteringStarted(f);
        var panel = f.Panels.Single(p => p.PageId == pencil.PageId);
        var item = new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Artwork, "Lệch", new RegionCoordinateDto(0.5, 0.5, 1.4, 0.2));

        (await new ReopenStageTaskCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, pencil.Id, f.EditorId, "Sửa", Items: [item]), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        pencil.Status.Should().Be(StageTaskStatus.Approved);
        f.ChangeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Reopen_WithPanelOfAnotherPage_IsValidationError()
    {
        var f = new Fixture();
        var (pencil, _, _) = await PencilDoneInkAndLetteringStarted(f);
        var otherPagePanel = f.Panels.First(p => p.PageId != pencil.PageId);

        var reopen = await new ReopenStageTaskCommandHandler(f.Db.Object)
            .Handle(new(f.Chapter.Id, pencil.Id, f.EditorId, "Tóc sai màu", [otherPagePanel.Id]), default);

        reopen.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        pencil.Status.Should().Be(StageTaskStatus.Approved);
    }

    [Fact]
    public async Task Reopen_WithoutReason_IsValidationError()
    {
        var f = new Fixture();
        var (pencil, _, _) = await PencilDoneInkAndLetteringStarted(f);
        (await new ReopenStageTaskCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, pencil.Id, f.ProducerId, " "), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task Unassign_ReturnsCellsToUnassigned_ClosesEmptyLot_AndRejectsApprovedCell()
    {
        var f = new Fixture();
        var (pencil, ink, _) = await PencilDoneInkAndLetteringStarted(f);
        var handler = new UnassignStageTasksCommandHandler(f.Db.Object);

        (await handler.Handle(new(f.Chapter.Id, [ink.Id, pencil.Id], f.ProducerId), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        ink.LotId.Should().NotBeNull();

        (await handler.Handle(new(f.Chapter.Id, [ink.Id], f.ProducerId), default)).IsSuccess.Should().BeTrue();
        ink.Status.Should().Be(StageTaskStatus.Unassigned);
        f.Lots.Single(l => l.PipelineStageId == f.Ink.Id).Status.Should().Be(StageTaskLotStatus.Closed);
        (await f.Assign(false, f.Lot(f.Ink, f.ArtistId, ink))).IsSuccess.Should().BeTrue();
    }

    /// <summary>BR-01 + BR-14: mỗi lần nộp ghi một bản; công đoạn không cổng tự duyệt; duyệt báo người làm và người kế tiếp.</summary>
    [Fact]
    public async Task Submissions_AreRecordedPerAttempt_AndNotificationsReachAssignees()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        f.Notifications.Where(n => n.Type == NotificationType.AssignmentAssigned).Select(n => n.UserId)
            .Should().BeEquivalentTo([f.ArtistId, f.ArtistId, f.ArtistId, f.LettererId]);

        var pencil = f.Cell(f.Pencil, 0);
        await f.Start(pencil, f.ArtistId);
        await f.Submit(f.ArtistId, pencil);

        // Pencil không có cổng: lần nộp tự duyệt, Ink (Artist) và Lettering (Letterer) được báo đến lượt
        var first = f.Submissions.Single(s => s.StageTaskId == pencil.Id);
        first.Status.Should().Be(SubmissionStatus.Approved);
        pencil.CurrentSubmissionId.Should().Be(first.Id);
        f.Notifications.Where(n => n.Type == NotificationType.AssignmentReady).Select(n => n.UserId)
            .Should().BeEquivalentTo([f.ArtistId, f.LettererId]);

        var ink = f.Cell(f.Ink, 0);
        await f.Start(ink, f.ArtistId);
        await f.Submit(f.ArtistId, ink);
        var color = f.Cell(f.Color, 0);
        await f.Start(color, f.ArtistId);
        await f.Submit(f.ArtistId, color);
        var panel = f.Panels.First(p => p.PageId == color.PageId);
        await new RequestStageTaskChangesCommandHandler(f.Db.Object, f.PageRepo.Object).Handle(new(f.Chapter.Id, color.Id, f.EditorId, [new(panel.Id, ChangeRequestLayer.Artwork, "Sửa")]), default);
        await f.Start(color, f.ArtistId);
        await f.Submit(f.ArtistId, color);
        await f.SubmitLettering(0);
        (await f.Approve(color, f.EditorId)).IsSuccess.Should().BeTrue();

        var history = await new GetStageTaskSubmissionsQueryHandler(f.Db.Object).Handle(new(f.Chapter.Id, color.Id), default);
        history.Value!.Select(s => (s.AttemptNumber, s.Status)).Should().Equal((2, "Approved"), (1, "Rejected"));
        f.Notifications.Should().Contain(n => n.UserId == f.ArtistId && n.Type == NotificationType.AssignmentApproved);
    }

    [Fact]
    public async Task Reopen_And_Unassign_NotifyAffectedAssignees()
    {
        var f = new Fixture();
        var (pencil, ink, _) = await PencilDoneInkAndLetteringStarted(f);
        f.Notifications.Clear();

        await new ReopenStageTaskCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, pencil.Id, f.ProducerId, "Sai bố cục"), default);
        f.Notifications.Where(n => n.Type == NotificationType.AssignmentUpdated).Select(n => n.UserId)
            .Should().BeEquivalentTo([f.ArtistId, f.LettererId]);
        f.Notifications.Should().Contain(n => n.UserId == f.ArtistId && n.Type == NotificationType.AssignmentChangesRequested);
        f.AuditLogs.Should().ContainSingle(a => a.Action == "STAGE_TASK_REOPENED" && a.EntityId == pencil.Id.ToString()
                                                && a.UserId == f.ProducerId && a.Details == "Sai bố cục");

        await f.Start(pencil, f.ArtistId);
        await f.Submit(f.ArtistId, pencil);
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        await new ResolveStageTaskImpactCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, ink.Id, f.ProducerId, Keep: true), default);
        await new UnassignStageTasksCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, [ink.Id], f.ProducerId), default);
        f.Notifications.Should().Contain(n => n.UserId == f.ArtistId && n.Type == NotificationType.AssignmentUnassigned);
    }

    // ---- Lát cắt 3: phần còn lại của hệ thống đọc lưới ----

    /// <summary>Quyền ghi canvas theo ô lưới: chỉ người giữ ô đang làm; người khác, ô chưa bắt đầu, ô đã nộp đều bị chặn.</summary>
    [Fact]
    public async Task WorkScopeGuard_FollowsGridCells()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        var page = f.Pages[0].Id;
        var otherArtist = Guid.NewGuid();
        f.AddMember(otherArtist, WorkspaceRole.Artist);
        async Task<string?> Deny(Guid user) => (await WorkScopeGuard.DenyAsync(f.Db.Object, user, page, null, default))?.Message;

        (await Deny(f.ArtistId)).Should().Contain("Bắt đầu");          // ô Pencil mới Assigned
        var pencil = f.Cell(f.Pencil, 0);
        await f.Start(pencil, f.ArtistId);
        (await Deny(f.ArtistId)).Should().BeNull();
        (await WorkScopeGuard.DenyAsync(f.Db.Object, f.ArtistId, page, null, default, layout: true))?.Message
            .Should().BeNull("Pencil là công đoạn vẽ đầu tiên nên được sửa khung");
        (await Deny(otherArtist)).Should().Contain("người khác");
        (await Deny(f.LettererId)).Should().Contain("Bắt đầu");        // Letterer giữ ô Lettering chưa bắt đầu

        await f.Submit(f.ArtistId, pencil);                                // Pencil không cổng → Approved; Ink còn Assigned
        (await Deny(f.ArtistId)).Should().Contain("Bắt đầu");
        (await WorkScopeGuard.DenyAsync(f.Db.Object, otherArtist, f.Pages[1].Id, null, default))?.Message
            .Should().Contain("không có ô việc", "chương đã dùng lưới: trang chưa giao thì không ai ngoài Producer sửa");

        // Ink và Color xong → Pencil/Ink/Color của trang 1 đều Approved: Artist không còn sửa được trang đã duyệt
        var ink = f.Cell(f.Ink, 0);
        await f.Start(ink, f.ArtistId);
        (await Deny(f.ArtistId)).Should().BeNull("Ink vẫn vẽ được lên trang");
        (await WorkScopeGuard.DenyAsync(f.Db.Object, f.ArtistId, page, null, default, layout: true))?.Message
            .Should().Contain("Bố cục khung", "Ink không được đổi khung Pencil đã duyệt");
        var inkPanel = f.Panels.Single(p => p.PageId == page);
        // DbSet giả không chạy Include: gắn sẵn điều hướng Page như EF nạp
        typeof(Panel).GetProperty(nameof(Panel.Page))!.SetValue(inkPanel, f.Pages[0]);
        (await new AssignPanelScriptLinesCommandHandler(f.Db.Object).Handle(new(inkPanel.Id, [], f.ArtistId), default))
            .ErrorCode.Should().Be(ResultErrorCodes.ScriptFrozen, "sau Gate 1 dòng kịch bản đã gắn khung theo kịch bản (TASK-74.1)");
        await f.Submit(f.ArtistId, ink);
        var color = f.Cell(f.Color, 0);
        if (color.Status != StageTaskStatus.Unassigned)
        {
            await f.Start(color, f.ArtistId);
            await f.Submit(f.ArtistId, color);
            await f.SubmitLettering(0);
            await new ApproveStageTaskCommandHandler(f.Db.Object, f.PageRepo.Object).Handle(new(f.Chapter.Id, color.Id, f.EditorId, color.CurrentSubmissionId!.Value), default);
            (await Deny(f.ArtistId)).Should().Contain("mở lại trang", "trang đã duyệt: báo lối mở lại thay vì thiếu ô việc");
        }
    }

    /// <summary>BC-03: trang đã duyệt thì Producer cũng không sửa trực tiếp (409, cần mở lại); mở lại xong thì sửa được.</summary>
    [Fact]
    public async Task WorkScopeGuard_ApprovedPage_BlocksProducerUntilReopen()
    {
        var f = new Fixture();
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        var page = f.Pages[0].Id;
        Task<WorkScopeDenial?> Deny(Guid user, bool layout = false) =>
            WorkScopeGuard.DenyAsync(f.Db.Object, user, page, null, default, layout);

        var colors = await f.SubmitColorBothPages();
        (await Deny(f.ProducerId))!.Code.Should().Be(ResultErrorCodes.PageAwaitingReview);

        (await f.ApproveMany(f.EditorId, colors)).IsSuccess.Should().BeTrue();
        f.Tasks.Where(t => t.PageId == page && t.Status != StageTaskStatus.Cancelled)
            .Should().OnlyContain(t => t.Status == StageTaskStatus.Approved, "Gate 2 duyệt cả nhánh tranh lẫn Lettering của trang");

        foreach (var layout in new[] { false, true })
        {
            var blocked = await Deny(f.ProducerId, layout);
            blocked.Should().NotBeNull();
            blocked!.Code.Should().Be(ResultErrorCodes.PageApproved);
            blocked.Message.Should().Contain("mở lại trang");
        }
        var letterer = await Deny(f.LettererId);
        letterer!.Code.Should().Be(ResultErrorCodes.PageApproved, "trang đã duyệt thì Letterer cũng phải chờ mở lại");
        letterer.Message.Should().Contain("mở lại trang");

        var reopen = await new ReopenStageTaskCommandHandler(f.Db.Object)
            .Handle(new(f.Chapter.Id, f.Cell(f.Lettering, 0).Id, f.ProducerId, "Sửa lời thoại"), default);
        reopen.IsSuccess.Should().BeTrue(reopen.ErrorMessage);

        (await Deny(f.ProducerId)).Should().BeNull("trang đã mở lại");
        (await Deny(f.LettererId)).Should().BeNull("Letterer giữ ô Lettering vừa mở lại (ReworkRequired)");
        (await WorkScopeGuard.DenyAsync(f.Db.Object, f.ProducerId, f.Pages[1].Id, null, default))!.Code
            .Should().Be(ResultErrorCodes.PageApproved, "trang khác vẫn đã duyệt");
    }

    [Fact]
    public async Task ChapterLockGate_BlocksUnfinishedAndOutdatedGridCells_OnlyWhenGridIsUsed()
    {
        var f = new Fixture();
        (await ChapterLockGate.EvaluateAsync(f.Db.Object, f.Chapter, default))
            .Should().NotContain(i => i.Code == "TASK_GRID_NOT_APPROVED", "chưa sinh ô thì chương chưa dùng lưới");
        await f.Generate();
        (await ChapterLockGate.EvaluateAsync(f.Db.Object, f.Chapter, default))
            .Should().Contain(i => i.Code == "TASK_GRID_NOT_APPROVED" && i.Blocking, "đã sinh ô mà chưa giao thì chưa duyệt chương được");

        var (pencil, _, _) = await PencilDoneInkAndLetteringStarted(f);
        await new ReopenStageTaskCommandHandler(f.Db.Object).Handle(new(f.Chapter.Id, pencil.Id, f.ProducerId, "Sửa"), default);

        var gate = await ChapterLockGate.EvaluateAsync(f.Db.Object, f.Chapter, default);
        gate.Should().Contain(i => i.Code == "TASK_GRID_NOT_APPROVED" && i.Blocking);
        gate.Should().Contain(i => i.Code == "IMPACT_FLAGS" && i.Count == 2);
        gate.Should().NotContain(i => i.Code == "PAGES_WITHOUT_WORK" && i.Count == 2);
    }

    // ---- Hoàn thiện lưới trước Clean Cutover ----

    [Fact]
    public async Task Submit_GatedCell_NotifiesEditor_AndSnapshotsCanvasLayoutAndScriptVersion()
    {
        var f = new Fixture();
        var script = ScriptVersion.Create(f.Chapter.Id, 3, "v3", f.ProducerId, "hash", "[]", 0);
        f.ScriptVersions.Add(script);
        await f.AssignPageOne();
        foreach (var stage in new[] { f.Pencil, f.Ink })
        {
            await f.Start(f.Cell(stage, 0), f.ArtistId);
            await f.Submit(f.ArtistId, f.Cell(stage, 0));
        }
        f.Notifications.Should().NotContain(n => n.Type == NotificationType.AssignmentSubmitted, "Pencil/Ink không có cổng duyệt");

        var color = f.Cell(f.Color, 0);
        await f.Start(color, f.ArtistId);
        await f.Submit(f.ArtistId, color);

        f.Notifications.Should().ContainSingle(n => n.Type == NotificationType.AssignmentSubmitted).Which.UserId.Should().Be(f.EditorId);
        var submission = f.Submissions.Single(s => s.StageTaskId == color.Id);
        submission.ScriptVersionId.Should().Be(script.Id);
        submission.CanvasVersionsJson.Should().Contain(f.Pages[0].Id.ToString()).And.Contain("7");
        submission.CanvasVersionsJson.Should().NotContain(f.Pages[1].Id.ToString());
    }

    [Fact]
    public async Task Submit_PinsFrozenScriptVersion_NotNewerDraft()
    {
        var f = new Fixture();
        var frozen = ScriptVersion.Create(f.Chapter.Id, 3, "v3 đóng băng", f.ProducerId, "h3", "[]", 0);
        var draft = ScriptVersion.Create(f.Chapter.Id, 4, "v4 nháp sau khi mở băng", f.ProducerId, "h4", "[]", 0);
        f.ScriptVersions.AddRange([frozen, draft]);
        typeof(Chapter).GetProperty(nameof(Chapter.FrozenScriptVersionId))!.SetValue(f.Chapter, frozen.Id);
        await f.AssignPageOne();

        var pencil = f.Cell(f.Pencil, 0);
        await f.Start(pencil, f.ArtistId);
        await f.Submit(f.ArtistId, pencil);

        // BR-01/BR-08: người làm vẽ theo bản đã đóng băng, không phải nháp Writer đang sửa
        f.Submissions.Single(s => s.StageTaskId == pencil.Id).ScriptVersionId.Should().Be(frozen.Id);
    }

    [Fact]
    public async Task Generate_CancelsUnassignedCellsOfDisabledStage_AndRevivesThemWhenReEnabled()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        f.Ink.SetEnabled(false);

        var off = await f.Generate();
        off.Value!.Cancelled.Should().Be(1, "chỉ ô Ink trang 2 chưa giao; ô Ink trang 1 đã giao thì giữ");
        f.Cell(f.Ink, 1).Status.Should().Be(StageTaskStatus.Cancelled);
        f.Cell(f.Ink, 0).Status.Should().Be(StageTaskStatus.Assigned);

        f.Ink.SetEnabled(true);
        (await f.Generate()).Value!.Created.Should().Be(1);
        f.Cell(f.Ink, 1).Status.Should().Be(StageTaskStatus.Unassigned);
    }

    [Fact]
    public async Task PipelineEdits_AreBlockedWhileGridHasWorkInFlight()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        await f.Start(f.Cell(f.Pencil, 0), f.ArtistId);

        (await SeriesPipelineStore.StructureLockedReasonAsync(f.Db.Object, f.Chapter.SeriesId, default)).Should().Contain("đang làm dở");
        (await SeriesPipelineStore.StageInUseOnGridReasonAsync(f.Db.Object, f.Pencil.Id, default)).Should().NotBeNull();
        (await SeriesPipelineStore.StageInUseOnGridReasonAsync(f.Db.Object, f.Review.Id, default))
            .Should().BeNull("Review chưa có ô được giao nên tắt được");
    }

    [Fact]
    public async Task MyTaskLots_ListsCallerLotsWithStartableCells()
    {
        var f = new Fixture();
        await f.AssignPageOne();

        var artist = await new GetMyTaskLotsQueryHandler(f.Db.Object).Handle(new GetMyTaskLotsQuery(f.WorkspaceId, f.ArtistId), default);
        var letterer = await new GetMyTaskLotsQueryHandler(f.Db.Object).Handle(new GetMyTaskLotsQuery(f.WorkspaceId, f.LettererId), default);

        artist.Value!.Select(l => l.StageName).Should().Equal("Pencil", "Ink", "Color");
        artist.Value![0].Tasks.Should().ContainSingle().Which.IsStartable.Should().BeTrue();
        artist.Value![1].Tasks.Single().IsStartable.Should().BeFalse("Ink chờ Pencil");
        letterer.Value!.Should().ContainSingle().Which.Tasks.Single().PageNumber.Should().Be(1);
    }

    /// <summary>UIQ-11q: việc xuyên Studio — Artist thấy lô của mình, Editor của Series thấy hàng chờ duyệt.</summary>
    [Fact]
    public async Task MyWork_GroupsAssignedLotsAndEditorReviewQueueByStudio()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        foreach (var stage in new[] { f.Pencil, f.Ink, f.Color }) // Color là công đoạn có cổng duyệt
        {
            (await f.Start(f.Cell(stage, 0), f.ArtistId)).IsSuccess.Should().BeTrue();
            (await f.Submit(f.ArtistId, f.Cell(stage, 0))).IsSuccess.Should().BeTrue();
        }
        var studio = StudioWorkspace.Create("Studio A", f.ProducerId);
        var idProp = typeof(StudioWorkspace).GetProperty(nameof(StudioWorkspace.Id))!;
        (idProp.DeclaringType!.GetProperty(nameof(StudioWorkspace.Id))!.SetMethod
            ?? throw new InvalidOperationException("Id setter")).Invoke(studio, [f.WorkspaceId]);
        f.Db.Setup(d => d.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { studio }));
        // BWC-BE-MW: Việc của tôi đọc thêm ô việc Bible; Series này chưa có Bible
        f.Db.Setup(d => d.SeriesBibles).Returns(DbSetMockHelper.CreateDbSetMock(new List<PanelForge.Domain.Entities.Bible.SeriesBible>()));
        f.Db.Setup(d => d.BibleEntries).Returns(DbSetMockHelper.CreateDbSetMock(new List<PanelForge.Domain.Entities.Bible.BibleEntry>()));
        f.Db.Setup(d => d.ChapterBibleBindings).Returns(DbSetMockHelper.CreateDbSetMock(new List<ChapterBibleBinding>()));
        f.Db.Setup(d => d.PanelBibleVariants).Returns(DbSetMockHelper.CreateDbSetMock(new List<PanelBibleVariant>()));
        var handler = new GetMyWorkQueryHandler(f.Db.Object);

        var artist = (await handler.Handle(new GetMyWorkQuery(f.ArtistId), default)).Value!;
        var editor = (await handler.Handle(new GetMyWorkQuery(f.EditorId), default)).Value!;
        var stranger = (await handler.Handle(new GetMyWorkQuery(Guid.NewGuid()), default)).Value!;

        artist.Should().ContainSingle().Which.Lots.Should().NotBeEmpty();
        artist[0].WorkspaceName.Should().Be("Studio A");
        artist[0].ReviewQueue.Should().BeEmpty("Artist không giữ vai trò Editor ở Series");
        editor.Should().ContainSingle().Which.ReviewQueue.Should().ContainSingle(i => i.StageName == "Color");
        stranger.Should().BeEmpty();
    }

    [Fact]
    public async Task ReviewQueue_ListsSubmittedGatedCells()
    {
        var f = new Fixture();
        await f.AssignPageOne();
        foreach (var stage in new[] { f.Pencil, f.Ink, f.Color })
        {
            (await f.Start(f.Cell(stage, 0), f.ArtistId)).IsSuccess.Should().BeTrue();
            (await f.Submit(f.ArtistId, f.Cell(stage, 0))).IsSuccess.Should().BeTrue();
        }

        var queue = await new GetTaskGridReviewQueueQueryHandler(f.Db.Object).Handle(new GetTaskGridReviewQueueQuery(f.WorkspaceId), default);

        var item = queue.Value!.Should().ContainSingle().Subject;
        item.StageName.Should().Be("Color");
        item.AssigneeUserId.Should().Be(f.ArtistId);
        item.AttemptNumber.Should().Be(1);
        item.CurrentSubmissionId.Should().Be(f.Cell(f.Color, 0).CurrentSubmissionId!.Value);
        item.AwaitingStageName.Should().Be("Lettering", "Gate 2 ghép: chữ của trang chưa nộp");

        // Đang có người duyệt: hàng đợi trả tên người giữ khoá, FE khỏi gọi danh sách thành viên
        var editor = User.Create("ed@test.com", "Biên tập A");
        f.Users.Add(editor);
        f.Tasks.Single(t => t.Id == item.TaskId).OpenReview(editor.Id);
        var locked = (await new GetTaskGridReviewQueueQueryHandler(f.Db.Object).Handle(new GetTaskGridReviewQueueQuery(f.WorkspaceId), default)).Value!.Single();
        locked.ReviewerName.Should().Be("Biên tập A");
        locked.IsInputOutdated.Should().BeFalse();

        // Công đoạn bị tắt thì ô của nó không còn trong hàng đợi
        f.Color.SetEnabled(false);
        (await new GetTaskGridReviewQueueQueryHandler(f.Db.Object).Handle(new GetTaskGridReviewQueueQuery(f.WorkspaceId), default)).Value!.Should().BeEmpty();
    }

    // ── REV-01/02/03: phiếu sửa cấp khung trên lưới ──

    private static Task<Result<StageTaskDto>> RequestChanges(Fixture f, StageTask task, params StageTaskChangeItemRequest[] items) =>
        new RequestStageTaskChangesCommandHandler(f.Db.Object, f.PageRepo.Object)
            .Handle(new(f.Chapter.Id, task.Id, f.EditorId, items), default);

    /// <summary>TASK-425.36: lý do có sẵn "lệch bước trước" chỉ cho bản Lên nét / Tô phẳng có AI (lớp tranh), lưu trên phiếu sửa để đếm chỉ số.</summary>
    [Fact]
    public async Task RequestChanges_AiDeviatesFromPreviousStage_OnlyForAiTransformVersion_StoredOnChangeRequest()
    {
        var f = new Fixture();
        f.Color.SetAiImage(AiImageTool.FlatColor, false);
        var page = f.Pages[0];
        var panel = f.Panels.Single(p => p.PageId == page.Id);
        var aiFlat = AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), f.Chapter.Id, page.Id, f.Color.Id, 2, null, "flat.png",
            f.ArtistId, panel.Id, sourceAiImageDraftId: Guid.NewGuid());
        aiFlat.CreatedAt = DateTime.UtcNow.AddYears(2);
        f.Artwork.Add(aiFlat);
        var colors = await f.SubmitColorBothPages();
        const ChangeRequestReason deviation = ChangeRequestReason.AiDeviatesFromPreviousStage;
        var otherPanel = f.Panels.Single(p => p.PageId == f.Pages[1].Id);

        (await RequestChanges(f, colors[1], new StageTaskChangeItemRequest(otherPanel.Id, ChangeRequestLayer.Artwork, "Lệch", Reason: deviation)))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation, "bản nộp trang 2 không có ảnh AI");
        (await RequestChanges(f, colors[0], new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Lettering, "Lệch", Reason: deviation)))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation, "chỉ lớp tranh");
        f.ChangeRequests.Should().BeEmpty();

        var ok = await RequestChanges(f, colors[0],
            new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Artwork, "Mất chi tiết bàn tay so với bản Ink", Reason: deviation));

        ok.IsSuccess.Should().BeTrue(ok.ErrorMessage);
        f.ChangeRequests.Should().ContainSingle().Which.Reason.Should().Be(deviation);
    }

    [Fact]
    public async Task RequestChanges_AiDeviatesFromPreviousStage_AllowsAnyPanelWhenWholePageArtworkHasAiLineage()
    {
        var f = new Fixture();
        f.Color.SetAiImage(AiImageTool.FlatColor, false);
        var page = f.Pages[0];
        var panel1 = f.Panels.Single(p => p.PageId == page.Id);
        var panel2 = Panel.Create(page.Id, 2, 2, "{\"x\":10,\"y\":0,\"width\":10,\"height\":10}");
        f.Panels.Add(panel2);

        var wholePageAi = AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), f.Chapter.Id, page.Id, f.Color.Id, 2, null, "whole-ai.png",
            f.ArtistId, panelId: null, sourceAiImageDraftId: Guid.NewGuid());
        wholePageAi.CreatedAt = DateTime.UtcNow.AddYears(2);
        f.Artwork.Add(wholePageAi);
        var colors = await f.SubmitColorBothPages();
        const ChangeRequestReason deviation = ChangeRequestReason.AiDeviatesFromPreviousStage;
        var otherPanel = f.Panels.Single(p => p.PageId == f.Pages[1].Id);

        (await RequestChanges(f, colors[1], new StageTaskChangeItemRequest(otherPanel.Id, ChangeRequestLayer.Artwork, "Lệch", Reason: deviation)))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation, "trang 2 không có ảnh AI");

        var ok = await RequestChanges(f, colors[0],
            new StageTaskChangeItemRequest(panel1.Id, ChangeRequestLayer.Artwork, "Lệch khung 1", Reason: deviation),
            new StageTaskChangeItemRequest(panel2.Id, ChangeRequestLayer.Artwork, "Lệch khung 2", Reason: deviation));

        ok.IsSuccess.Should().BeTrue(ok.ErrorMessage);
        f.ChangeRequests.Should().HaveCount(2);
        f.ChangeRequests.Should().OnlyContain(c => c.Reason == deviation);
    }

    /// <summary>Q35 / BR-39: Trả sửa gồm 2 mục cho 2 khung tranh sinh đúng 2 ChangeRequest cho từng khung;
    /// lỗi Tranh trên khung có bóng bật Check Balloon Fit; nộp lại báo đã sửa, duyệt thì Editor xác minh.</summary>
    [Fact]
    public async Task RequestChanges_TwoPanels_CreatesTwoChangeRequests_ThenResubmitResolves_AndApproveVerifies()
    {
        var f = new Fixture();
        var color = (await f.SubmitColorBothPages())[0];
        var page = f.Pages[0];
        var left = f.Panels.Single(p => p.PageId == page.Id);
        var right = Panel.Create(page.Id, 2, 2, "{\"x\":10,\"y\":0,\"width\":10,\"height\":10}");
        f.Panels.Add(right);
        page.AddElement("SPEECH_BALLOON", 10, 10, 100, 60, 1, f.LettererId, content: "Hi", panelId: left.Id);
        f.PageRepo.Setup(r => r.GetAsync(page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(page);

        var result = await RequestChanges(f, color,
            new StageTaskChangeItemRequest(left.Id, ChangeRequestLayer.Artwork, "Bóng đổ sai hướng trái", new RegionCoordinateDto(0.05, 0, 0.1, 0.1)),
            new StageTaskChangeItemRequest(right.Id, ChangeRequestLayer.Artwork, "Bóng đổ sai hướng phải", new RegionCoordinateDto(0.15, 0, 0.1, 0.1)));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        color.Status.Should().Be(StageTaskStatus.ReworkRequired);
        f.ChangeRequests.Should().HaveCount(2);
        f.ChangeRequests.Select(c => c.PanelId).Should().BeEquivalentTo(new Guid?[] { left.Id, right.Id });
        f.ChangeRequests.Should().OnlyContain(c => c.StageTaskId == color.Id && c.ResponsibleUserId == f.ArtistId);
        left.BalloonCheckRequestedAt.Should().NotBeNull("khung có bóng thoại");
        right.BalloonCheckRequestedAt.Should().BeNull("khung không có bóng thì không có gì để kiểm");

        (await f.Start(color, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, color)).IsSuccess.Should().BeTrue();
        f.ChangeRequests.Should().OnlyContain(c => c.Status == ChangeRequestStatus.Resolved);

        (await AckBalloons(f, 0, f.LettererId)).IsSuccess.Should().BeTrue();
        var approved = await f.Approve(color, f.EditorId);
        approved.IsSuccess.Should().BeTrue(approved.ErrorMessage);
        f.ChangeRequests.Should().OnlyContain(c => c.Status == ChangeRequestStatus.Verified);
    }

    /// <summary>Lỗi lớp Chữ khi duyệt ô Color: phiếu sang ô Lettering cùng trang (đã tự duyệt thì mở lại), Letterer chịu trách nhiệm.</summary>
    [Fact]
    public async Task RequestChanges_LetteringLayer_ReturnsOnlyLetteringCell_AndBlocksApproveUntilLettererResubmits()
    {
        var f = new Fixture();
        var color = (await f.SubmitColorBothPages())[0];
        var panel = f.Panels.First(p => p.PageId == color.PageId);
        var lettering = f.Cell(f.Lettering, 0);
        lettering.Status.Should().Be(StageTaskStatus.Approved, "Lettering không có cổng: nộp là duyệt");

        var result = await RequestChanges(f, color, new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Lettering, "Thoại tràn bóng"));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var cr = f.ChangeRequests.Should().ContainSingle().Subject;
        cr.StageTaskId.Should().Be(lettering.Id);
        cr.ResponsibleUserId.Should().Be(f.LettererId);
        lettering.Status.Should().Be(StageTaskStatus.ReworkRequired);
        color.Status.Should().Be(StageTaskStatus.Submitted, "trả lớp Chữ không bắt Artist nộp lại Color");
        f.Notifications.Should().Contain(n => n.UserId == f.LettererId && n.Type == NotificationType.AssignmentChangesRequested);

        (await f.Approve(color, f.EditorId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "Gate 2: Lettering chưa nộp lại");

        await f.SubmitLettering(0);
        cr.Status.Should().Be(ChangeRequestStatus.Resolved, "Letterer nộp lại là báo đã sửa, chưa tự xác minh");
        (await f.Approve(color, f.EditorId)).IsSuccess.Should().BeTrue();
        cr.Status.Should().Be(ChangeRequestStatus.Verified);
    }

    /// <summary>UHC-S10: phiếu chỉ gửi sang ô Chữ vẫn phải tôn trọng khoá duyệt của Editor khác trên ô tranh.</summary>
    [Fact]
    public async Task RequestChanges_LetteringLayer_WhileAnotherEditorReviewsColor_IsConflict()
    {
        var f = new Fixture();
        var color = (await f.SubmitColorBothPages())[0];
        var panel = f.Panels.First(p => p.PageId == color.PageId);
        var item = new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Lettering, "Thoại tràn bóng");
        color.OpenReview(Guid.NewGuid());

        (await RequestChanges(f, color, item)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        f.ChangeRequests.Should().BeEmpty();
        f.Cell(f.Lettering, 0).Status.Should().Be(StageTaskStatus.Approved);

        color.ReleaseReview();
        color.OpenReview(f.EditorId);
        (await RequestChanges(f, color, item)).IsSuccess.Should().BeTrue();
    }

    /// <summary>
    /// Q41/BR-39: Letter đã nộp nhưng nhánh tranh (Ink) còn đang làm. Duyệt chờ đủ nhánh, còn trả sửa lớp Chữ thì làm riêng được:
    /// chỉ ô Letter về ReworkRequired, Ink giữ nguyên, Letterer nhận phiếu. Người làm chữ không tự trả ô mình (BR-06).
    /// </summary>
    [Fact]
    public async Task RequestChanges_LetteringLayer_WhileInkStillInProgress_ReturnsOnlyLetter()
    {
        var f = new Fixture();
        f.Pencil.UpdateDetails("Pencil", null, WorkspaceRole.Artist, true, 1);
        f.Lettering.UpdateDetails("Lettering", null, WorkspaceRole.Letterer, true, 4);
        f.Color.SetEnabled(false);
        (await f.Generate()).IsSuccess.Should().BeTrue();
        (await f.Assign(false, f.Lot(f.Pencil, f.ArtistId, f.Cell(f.Pencil, 0)),
            f.Lot(f.Ink, f.ArtistId, f.Cell(f.Ink, 0)),
            f.Lot(f.Lettering, f.LettererId, f.Cell(f.Lettering, 0)))).IsSuccess.Should().BeTrue();
        var pencil = f.Cell(f.Pencil, 0);
        (await f.Start(pencil, f.ArtistId)).IsSuccess.Should().BeTrue();
        (await f.Submit(f.ArtistId, pencil)).IsSuccess.Should().BeTrue();
        (await f.Approve(pencil, f.EditorId)).IsSuccess.Should().BeTrue();
        var ink = f.Cell(f.Ink, 0);
        (await f.Start(ink, f.ArtistId)).IsSuccess.Should().BeTrue();
        await f.SubmitLettering(0);
        var letter = f.Cell(f.Lettering, 0);
        var panel = f.Panels.First(p => p.PageId == letter.PageId);
        (await f.Approve(letter, f.EditorId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "duyệt chờ Ink nộp");

        var self = await new RequestStageTaskChangesCommandHandler(f.Db.Object, f.PageRepo.Object).Handle(
            new(f.Chapter.Id, letter.Id, f.LettererId, [new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Lettering, "x")]), default);
        self.ErrorCode.Should().Be(ResultErrorCodes.Forbidden, "BR-06");

        var result = await RequestChanges(f, letter, new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Lettering,
            "Thoại tràn bóng", new RegionCoordinateDto(0.1, 0.2, 0.05, 0.03)));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var cr = f.ChangeRequests.Should().ContainSingle().Subject;
        cr.StageTaskId.Should().Be(letter.Id);
        cr.ResponsibleUserId.Should().Be(f.LettererId);
        cr.Layer.Should().Be(ChangeRequestLayer.Lettering);
        cr.PanelId.Should().Be(panel.Id);
        cr.RegionJson.Should().Contain("\"x\":0.1");
        letter.Status.Should().Be(StageTaskStatus.ReworkRequired);
        ink.Status.Should().Be(StageTaskStatus.InProgress, "trả lớp Chữ không đụng nhánh tranh");
        f.Notifications.Should().Contain(n => n.UserId == f.LettererId && n.Type == NotificationType.AssignmentChangesRequested);
        f.Notifications.Should().NotContain(n => n.UserId == f.ArtistId && n.Type == NotificationType.AssignmentChangesRequested);
    }

    [Fact]
    public async Task RequestChanges_Validation_ItemsEmptyOrMissingFieldsOrInvalidPanel()
    {
        var f = new Fixture();
        var color = (await f.SubmitColorBothPages())[0];
        var panel = f.Panels.First(p => p.PageId == color.PageId);
        var handler = new RequestStageTaskChangesCommandHandler(f.Db.Object, f.PageRepo.Object);

        // 1. Items rỗng -> 400
        var emptyRes = await handler.Handle(new(f.Chapter.Id, color.Id, f.EditorId, Items: []), default);
        emptyRes.ErrorCode.Should().Be(ResultErrorCodes.Validation);

        // 2. Thiếu comment -> 400
        var blankCommentRes = await handler.Handle(new(f.Chapter.Id, color.Id, f.EditorId, [new(panel.Id, ChangeRequestLayer.Artwork, " ")]), default);
        blankCommentRes.ErrorCode.Should().Be(ResultErrorCodes.Validation);

        // 3. Thiếu panelId -> 400
        var emptyPanelRes = await handler.Handle(new(f.Chapter.Id, color.Id, f.EditorId, [new(Guid.Empty, ChangeRequestLayer.Artwork, "Sửa nét")]), default);
        emptyPanelRes.ErrorCode.Should().Be(ResultErrorCodes.Validation);

        // 4. Panel không thuộc trang -> 400
        var wrongPanelRes = await handler.Handle(new(f.Chapter.Id, color.Id, f.EditorId, [new(Guid.NewGuid(), ChangeRequestLayer.Artwork, "Sửa nét")]), default);
        wrongPanelRes.ErrorCode.Should().Be(ResultErrorCodes.Validation);

        // 5. Region null hợp lệ
        var nullRegionRes = await handler.Handle(new(f.Chapter.Id, color.Id, f.EditorId, [new(panel.Id, ChangeRequestLayer.Artwork, "Sửa màu", null)]), default);
        nullRegionRes.IsSuccess.Should().BeTrue();

        // 6. Chỉ có comment mà không có mục/khung -> 400
        var commentOnlyRes = await handler.Handle(new(f.Chapter.Id, color.Id, f.EditorId, comment: "Cần vẽ lại"), default);
        commentOnlyRes.ErrorCode.Should().Be(ResultErrorCodes.Validation);

        // 7. PanelIds không có comment -> 400
        var panelWithoutCommentRes = await handler.Handle(new(f.Chapter.Id, color.Id, f.EditorId, comment: "", PanelIds: [panel.Id]), default);
        panelWithoutCommentRes.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task RequestChanges_ReworkRound3_NotifiesProducer_Round2DoesNot()
    {
        var f = new Fixture();
        f.AddMember(f.ProducerId, WorkspaceRole.Producer);
        var color = (await f.SubmitColorBothPages())[0];
        var panel = f.Panels.First(p => p.PageId == color.PageId);
        var handler = new RequestStageTaskChangesCommandHandler(f.Db.Object, f.PageRepo.Object);

        // Lần 1: ReworkRound = 1 -> không có cảnh báo
        var res1 = await handler.Handle(new(f.Chapter.Id, color.Id, f.EditorId, [new(panel.Id, ChangeRequestLayer.Artwork, "Sửa lần 1")]), default);
        res1.IsSuccess.Should().BeTrue();
        color.ReworkRound.Should().Be(1);
        f.Notifications.Should().NotContain(n => n.Type == NotificationType.ReworkLoopWarning);

        // Lần 2: ReworkRound = 2 -> không có cảnh báo
        await f.Start(color, f.ArtistId);
        await f.Submit(f.ArtistId, color);
        var res2 = await handler.Handle(new(f.Chapter.Id, color.Id, f.EditorId, [new(panel.Id, ChangeRequestLayer.Artwork, "Sửa lần 2")]), default);
        res2.IsSuccess.Should().BeTrue();
        color.ReworkRound.Should().Be(2);
        f.Notifications.Should().NotContain(n => n.Type == NotificationType.ReworkLoopWarning);

        // Lần 3: ReworkRound = 3 -> CÓ cảnh báo mềm gửi Producer
        await f.Start(color, f.ArtistId);
        await f.Submit(f.ArtistId, color);
        var res3 = await handler.Handle(new(f.Chapter.Id, color.Id, f.EditorId, [new(panel.Id, ChangeRequestLayer.Artwork, "Sửa lần 3")]), default);
        res3.IsSuccess.Should().BeTrue();
        color.ReworkRound.Should().Be(3);
        f.Notifications.Should().Contain(n => n.UserId == f.ProducerId && n.Type == NotificationType.ReworkLoopWarning);
    }

    [Fact]
    public async Task Approve_WithReopenedChangeRequest_IsConflict()
    {
        var f = new Fixture();
        var color = (await f.SubmitColorBothPages())[0];
        var panel = f.Panels.First(p => p.PageId == color.PageId);
        (await RequestChanges(f, color, new StageTaskChangeItemRequest(panel.Id, ChangeRequestLayer.Artwork, "Sai màu tóc"))).IsSuccess.Should().BeTrue();
        await f.Start(color, f.ArtistId);
        await f.Submit(f.ArtistId, color);
        f.ChangeRequests.Single().Reopen("Vẫn chưa đúng");

        var blocked = await f.Approve(color, f.EditorId);
        blocked.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        blocked.ErrorMessage.Should().Contain("phiếu sửa");
        (await f.ApproveMany(f.EditorId, color)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task RequestChanges_RegionOnChapterLevelCell_IsValidationError()
    {
        var f = new Fixture();
        (await f.Generate()).IsSuccess.Should().BeTrue();
        var review = f.Tasks.Single(t => t.PipelineStageId == f.Review.Id && t.PageId == null);
        (await RequestChanges(f, review, new StageTaskChangeItemRequest(Guid.NewGuid(), ChangeRequestLayer.Artwork, "x")))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task GetChapterTaskGrid_UpstreamDelayDays_ReturnsDelayWhenReadyAfterUpstreamDue()
    {
        var f = new Fixture();
        (await f.Generate()).IsSuccess.Should().BeTrue();
        var pencil1 = f.Cell(f.Pencil, 0);
        var pencil2 = f.Cell(f.Pencil, 1);
        var ink1 = f.Cell(f.Ink, 0);
        var ink2 = f.Cell(f.Ink, 1);
        var color1 = f.Cell(f.Color, 0);

        var pencilDue = DateTime.UtcNow.AddDays(3);
        (await f.Assign(false,
            new StageTaskLotRequest(f.Pencil.Id, f.ArtistId, [pencil1.Id, pencil2.Id], DueDate: pencilDue),
            f.Lot(f.Ink, f.ArtistId, ink1, ink2),
            f.Lot(f.Color, f.ArtistId, color1))).IsSuccess.Should().BeTrue();

        await f.Start(pencil1, f.ArtistId);
        await f.Submit(f.ArtistId, pencil1);
        // Ink trang 1 sẵn sàng sau hạn Pencil đúng 2 ngày; Ink trang 2 vẫn chờ khâu trước (ReadyAt null).
        typeof(StageTask).GetProperty(nameof(StageTask.ReadyAt))!.SetValue(ink1, pencilDue.AddDays(2));

        var grid = await new GetChapterTaskGridQueryHandler(f.Db.Object).Handle(new(f.Chapter.Id), default);
        grid.IsSuccess.Should().BeTrue();
        grid.Value!.Tasks.Single(t => t.Id == ink1.Id).UpstreamDelayDays.Should().Be(2);
        grid.Value.Tasks.Single(t => t.Id == ink2.Id).UpstreamDelayDays.Should().BeNull();
        grid.Value.Tasks.Single(t => t.Id == color1.Id).UpstreamDelayDays.Should().BeNull();
    }
}
