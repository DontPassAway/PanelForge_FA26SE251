using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PanelForge.Application.Features.Attention;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Notifications;

/// <summary>UHC-S1, S2, S3, S6–S9. Thực thể tự ghi giờ hiện tại, nên test dời mốc quét về tương lai thay vì sửa dữ liệu.</summary>
public class AttentionDetectorTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _editor = Guid.NewGuid();
    private readonly Guid _artist = Guid.NewGuid();
    private readonly Guid _publisher = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly PipelineDefinition _pipeline;
    private readonly PipelineStage _ink;

    public AttentionDetectorTests()
    {
        var studio = StudioWorkspace.Create("Studio", _owner);
        // Ngày tính theo giờ thật so với hôm nay, nên đếm cả cuối tuần để ca test không phụ thuộc thứ trong tuần (SWS-D18).
        studio.SetSchedule(StudioWorkspace.DefaultTimeZone, StudioWorkspace.DefaultDigestHour, skipWeekends: false);
        _series = DomainSeries.Create(studio.Id, "Moon", ReadingDirection.RightToLeft);
        _pipeline = PipelineDefinition.Create(studio.Id, "Manga", seriesId: _series.Id);
        _ink = _pipeline.AddStage("Ink", "ink", 1, allowedRole: WorkspaceRole.Artist, isApprovalGate: true);
        _db.AddRange(studio, _series, _pipeline,
            WorkspaceMember.Create(studio.Id, _editor, WorkspaceRole.Member), TestSlot.Of(_series.Id, _editor, WorkspaceRole.Editor),
            WorkspaceMember.Create(studio.Id, _artist, WorkspaceRole.Member), TestSlot.Of(_series.Id, _artist, WorkspaceRole.Artist),
            WorkspaceMember.Create(studio.Id, _publisher, WorkspaceRole.Publisher));
        _db.SaveChanges();
    }

    private static DateTime In(double hours) => DateTime.UtcNow.AddHours(hours);

    private Task<IReadOnlyList<AttentionCandidate>> Detect(IAttentionDetector detector, DateTime now) =>
        detector.DetectAsync(new AttentionScanContext(_db, null, now, new AttentionOptions()), default);

    private static IEnumerable<Guid> Users(AttentionCandidate candidate) => candidate.Notifications.Select(n => n.UserId);

    private Chapter AddChapter(bool inProduction = true, DateOnly? target = null)
    {
        var chapter = Chapter.Create(_series.Id, 1, targetReleaseDate: target);
        if (inProduction) chapter.InProduction();
        _db.Add(chapter);
        _db.SaveChanges();
        return chapter;
    }

    private StageTask AddSubmittedCell(Chapter chapter)
    {
        var lot = StageTaskLot.Create(_series.Id, chapter.Id, _ink.Id, _artist, WorkspaceRole.Artist, _owner, "Ink", In(-1));
        var cell = StageTask.Create(_series.Id, chapter.Id, _ink.Id, Guid.NewGuid());
        cell.AssignTo(lot.Id, prerequisitesApproved: true);
        cell.Start(prerequisitesApproved: true);
        var submission = StageTaskSubmission.Create(cell.Id, chapter.Id, _artist, 1, null, autoApproved: false);
        cell.Submit(submission.Id, isApprovalGate: true);
        _db.AddRange(lot, cell, submission);
        _db.SaveChanges();
        return cell;
    }

    [Fact]
    public async Task ReviewLock_WarnsHolder_ThenProducer_AndStopsOnRelease()
    {
        var cell = AddSubmittedCell(AddChapter());
        cell.OpenReview(_editor);
        _db.SaveChanges();
        var detector = new ReviewLockDetector(_db);

        (await Detect(detector, In(23))).Should().BeEmpty();
        Users((await Detect(detector, In(25))).Single()).Should().BeEquivalentTo([_editor]);
        Users((await Detect(detector, In(49))).Single()).Should().BeEquivalentTo([_editor, _owner]);

        cell.ReleaseReview();
        _db.SaveChanges();
        (await Detect(detector, In(49))).Should().BeEmpty();
    }

    [Fact]
    public void ReviewClaimedAt_OnlySetWhileUnderReview()
    {
        var cell = AddSubmittedCell(AddChapter());
        cell.ReviewClaimedAt.Should().BeNull();
        cell.OpenReview(_editor);
        cell.ReviewClaimedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(10));
        cell.MarkInputOutdated("Kịch bản đổi");
        cell.ReviewClaimedAt.Should().NotBeNull("ô vẫn đang được giữ duyệt");
        cell.ResolveImpact(keep: false, prerequisitesApproved: true);
        cell.ReviewClaimedAt.Should().BeNull();
    }

    [Fact]
    public async Task ReviewQueue_WarnsReviewer_ThenProducer_NeverTheWorker()
    {
        var chapter = AddChapter();
        AddSubmittedCell(chapter);
        var claimed = AddSubmittedCell(chapter);
        claimed.OpenReview(_editor);
        _db.SaveChanges();
        var detector = new ReviewQueueDetector(_db);

        (await Detect(detector, In(47))).Should().BeEmpty();
        var first = (await Detect(detector, In(49))).Single();
        Users(first).Should().BeEquivalentTo([_editor]);
        first.Notifications.Single().Title.Should().Contain("1 ô", "ô đang có người duyệt không nằm trong hàng đợi");
        Users((await Detect(detector, In(97))).Single()).Should().BeEquivalentTo([_editor, _owner]);

        (await Detect(new LotDetector(_db), In(49))).Should().BeEmpty("mọi ô đã nộp thì không nhắc người làm");
        (await Detect(new CellsStaleDetector(_db), In(49))).Should().BeEmpty();
    }

    private StageTaskLot AddLot(Chapter chapter, int cells, int readyCells)
    {
        var lot = StageTaskLot.Create(_series.Id, chapter.Id, _ink.Id, _artist, WorkspaceRole.Artist, _owner, "Ink", In(-1));
        _db.Add(lot);
        for (var i = 0; i < cells; i++)
        {
            var cell = StageTask.Create(_series.Id, chapter.Id, _ink.Id, Guid.NewGuid());
            cell.AssignTo(lot.Id, prerequisitesApproved: i < readyCells);
            _db.Add(cell);
        }
        _db.SaveChanges();
        return lot;
    }

    [Fact]
    public async Task LotDetector_AllCellsWaitingUpstream_RaisesNothing()
    {
        AddLot(AddChapter(), cells: 3, readyCells: 0);
        (await Detect(new LotDetector(_db), In(0))).Should().BeEmpty("ô chờ khâu trước chưa làm được nên không nhắc hạn");
    }

    [Fact]
    public async Task LotDetector_OneReadyCell_RaisesOverdue()
    {
        AddLot(AddChapter(), cells: 3, readyCells: 1);
        (await Detect(new LotDetector(_db), In(0))).Single().Key.Kind.Should().Be(AttentionKind.LotOverdue);
    }

    [Fact]
    public async Task LotDetector_OverdueUpstream_NotifiesDownstreamHolderWithC25Once()
    {
        var chapter = AddChapter();
        var color = _pipeline.AddStage("Color", "color", 2, allowedRole: WorkspaceRole.Artist);
        var downstreamHolder = Guid.NewGuid();
        var p1 = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 800, 1200, 300);
        var p2 = Page.CreateNew(chapter.Id, 2, LayoutFormat.StandardPage, 800, 1200, 300);
        var upstreamLot = StageTaskLot.Create(_series.Id, chapter.Id, _ink.Id, _artist, WorkspaceRole.Artist, _owner, "Ink", In(-2));
        var downstreamLot = StageTaskLot.Create(_series.Id, chapter.Id, color.Id, downstreamHolder, WorkspaceRole.Artist, _owner, "Color", In(48));
        var u1 = StageTask.Create(_series.Id, chapter.Id, _ink.Id, p1.Id);
        var u2 = StageTask.Create(_series.Id, chapter.Id, _ink.Id, p2.Id);
        u1.AssignTo(upstreamLot.Id, prerequisitesApproved: true);
        u2.AssignTo(upstreamLot.Id, prerequisitesApproved: true);
        var d1 = StageTask.Create(_series.Id, chapter.Id, color.Id, p1.Id);
        var d2 = StageTask.Create(_series.Id, chapter.Id, color.Id, p2.Id);
        d1.AssignTo(downstreamLot.Id, prerequisitesApproved: false);
        d2.AssignTo(downstreamLot.Id, prerequisitesApproved: false);
        _db.AddRange(p1, p2, WorkspaceMember.Create(_series.WorkspaceId, downstreamHolder, WorkspaceRole.Member),
            upstreamLot, downstreamLot, u1, u2, d1, d2);
        _db.SaveChanges();

        await AttentionTestScan.Run(_db, In(0));
        await AttentionTestScan.Run(_db, In(1));

        // SWS-D19: mục Warning vào bản tin đầu ngày thay vì báo ngay.
        _db.AttentionDigestEntries.Where(n => n.UserId == downstreamHolder)
            .Should().ContainSingle(n => n.Title == "Ink trang 1-2 đang trễ.");
    }

    private void AddSubmittedBranchCell(Chapter chapter, PipelineStage stage, Guid pageId, double submittedHoursAgo)
    {
        var lot = StageTaskLot.Create(_series.Id, chapter.Id, stage.Id, _artist, WorkspaceRole.Artist, _owner, stage.Name, In(-1));
        var cell = StageTask.Create(_series.Id, chapter.Id, stage.Id, pageId);
        cell.AssignTo(lot.Id, prerequisitesApproved: true);
        cell.Start(prerequisitesApproved: true);
        var submission = StageTaskSubmission.Create(cell.Id, chapter.Id, _artist, 1, null, autoApproved: false);
        cell.Submit(submission.Id, isApprovalGate: true);
        _db.AddRange(lot, cell, submission);
        _db.Entry(submission).Property(s => s.SubmittedAt).CurrentValue = In(-submittedHoursAgo);
        _db.SaveChanges();
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(50, true)]
    public async Task ReviewQueue_BranchesMerge_ClockStartsAtLastSubmission(double letteringHoursAgo, bool stale)
    {
        var branchInk = _pipeline.AddStage("Ink nhánh", "ink-branch", 2, allowedRole: WorkspaceRole.Artist, isApprovalGate: true);
        branchInk.SetTrack("A");
        var lettering = _pipeline.AddStage("Lettering", "lettering", 3, allowedRole: WorkspaceRole.Letterer, isApprovalGate: true);
        lettering.SetTrack("B");
        _db.SaveChanges();
        var chapter = AddChapter();
        var page = Guid.NewGuid();
        AddSubmittedBranchCell(chapter, branchInk, page, 60);
        AddSubmittedBranchCell(chapter, lettering, page, letteringHoursAgo);

        var found = await Detect(new ReviewQueueDetector(_db), In(0));
        found.Where(c => c.Key.Kind == AttentionKind.ReviewQueueStale).Should().HaveCount(stale ? 1 : 0,
            "trang chỉ duyệt được khi nhánh sau cùng nộp, nên giờ chờ tính từ lúc đó");
    }

    [Fact]
    public async Task ReviewQueue_OnlyWarnsSuggestedReviewer()
    {
        var suggested = Guid.NewGuid();
        AddSubmittedCell(AddChapter()).SuggestReviewer(suggested);
        _db.SaveChanges();

        Users((await Detect(new ReviewQueueDetector(_db), In(49))).Single()).Should().BeEquivalentTo([suggested]);
    }

    [Fact]
    public async Task ReleaseRisk_ComparesOpenCellsWithTimeLeft()
    {
        var chapter = AddChapter(target: DateOnly.FromDateTime(In(24 * 9)));
        var cell = AddSubmittedCell(chapter);
        var detector = new ReleaseRiskDetector(_db);

        (await Detect(detector, In(24))).Should().BeEmpty("mới qua khoảng 1/10 thời gian");
        Users((await Detect(detector, In(24 * 5))).Single()).Should().BeEquivalentTo([_owner, _publisher]);

        cell.OpenReview(_editor);
        cell.Approve();
        _db.SaveChanges();
        (await Detect(detector, In(24 * 5))).Should().BeEmpty("không còn ô mở");
        (await Detect(detector, In(24 * 11))).Single().Severity.Should().Be(AttentionSeverity.Critical);
    }

    [Fact]
    public async Task EditionDue_WarnsTranslatorsWithOpenPages_ThenOpenerAndProducer()
    {
        var chapter = AddChapter();
        var helper = Guid.NewGuid();
        var opener = Guid.NewGuid();
        var own = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 800, 1200, 300);
        var shared = Page.CreateNew(chapter.Id, 2, LayoutFormat.StandardPage, 800, 1200, 300);
        var edition = ChapterEdition.Create(chapter.Id, "en");
        edition.Open(_artist, null, opener, In(10));
        var review = PageTranslationReview.Create(edition.Id, chapter.Id, shared.Id, "en");
        review.AssignTranslator(helper);
        _db.AddRange(own, shared, edition, review);
        _db.SaveChanges();
        var detector = new EditionDueDetector(_db);

        (await Detect(detector, In(-20))).Should().BeEmpty();
        var due = (await Detect(detector, In(0))).Single();
        due.Key.Kind.Should().Be(AttentionKind.EditionDue);
        Users(due).Should().BeEquivalentTo([_artist, helper]);
        Users((await Detect(detector, In(40))).Single(c => c.Key.Kind == AttentionKind.EditionOverdue))
            .Should().BeEquivalentTo([_artist, helper, opener, _owner]);

        review.Submit(helper);
        _db.SaveChanges();
        Users((await Detect(detector, In(0))).Single()).Should().BeEquivalentTo([_artist]);
        var queue = (await Detect(detector, In(49))).Single(c => c.Key.Kind == AttentionKind.ReviewQueueStale);
        Users(queue).Should().BeEquivalentTo([_editor]);
    }

    [Fact]
    public async Task BibleDesign_WarnsArtist_ThenEditor_ThenEditorForWaitingConcept()
    {
        var bible = SeriesBible.Create(_series.Id, _series.WorkspaceId, "Moon");
        var entry = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "Mai", "Nữ chính");
        var revision = entry.AddRevision("v1", "{}", "hash", isInitialVersion: true);
        entry.SetDesignAssignee(_artist, DateOnly.FromDateTime(In(24 * 5)), _editor);
        _db.AddRange(bible, entry);
        _db.SaveChanges();
        var detector = new BibleDesignDueDetector(_db);

        (await Detect(detector, In(0))).Should().BeEmpty();
        Users((await Detect(detector, In(24 * 5))).Single()).Should().BeEquivalentTo([_artist]);
        Users((await Detect(detector, In(24 * 6))).Single()).Should().BeEquivalentTo([_artist, _editor]);

        revision.SubmitConcept(_artist, "https://img/mai.png", null);
        _db.AddRange(revision.Events.Where(e => _db.Entry(e).State == EntityState.Detached));
        _db.SaveChanges();
        (await Detect(detector, In(47))).Should().BeEmpty();
        var waiting = (await Detect(detector, In(24 * 3))).Single();
        waiting.Key.Kind.Should().Be(AttentionKind.ReviewQueueStale);
        Users(waiting).Should().BeEquivalentTo([_editor]);
    }

    [Fact]
    public async Task PreProductionIdle_IgnoresEmptyAndActiveChapters()
    {
        var chapter = AddChapter(inProduction: false);
        var detector = new PreProductionIdleDetector(_db);
        (await Detect(detector, In(24 * 8))).Should().BeEmpty("chương trống chỉ là kế hoạch");

        _db.Add(ScriptLine.Create(chapter.Id, 1, "Chào"));
        _db.SaveChanges();
        (await Detect(detector, In(24 * 6))).Should().BeEmpty();
        Users((await Detect(detector, In(24 * 8))).Single()).Should().BeEquivalentTo([_owner]);
    }

    /// <summary>InMemory chạy được cả biểu thức không dịch ra SQL. Ở đây câu truy vấn phải dịch xong rồi mới lỗi vì không có máy chủ.</summary>
    [Fact]
    public async Task Queries_TranslateToPostgres()
    {
        using var db = new PanelForgeDbContext(new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=x;Username=x;Timeout=1").Options);
        IAttentionDetector[] detectors = [new ChangeRequestDetector(db), new ReviewLockDetector(db), new ReviewQueueDetector(db),
            new ReleaseRiskDetector(db), new EditionDueDetector(db), new BibleDesignDueDetector(db), new PreProductionIdleDetector(db),
            new WalletDriftDetector(db), new SepayReconciliationDetector(db,
                Moq.Mock.Of<PanelForge.Application.Features.Payments.Queries.GetSepayReconciliation.ISepayTransactionsClient>(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<SepayReconciliationDetector>.Instance)];
        foreach (var detector in detectors)
        {
            var run = () => detector.DetectAsync(new AttentionScanContext(db, null, DateTime.UtcNow, new AttentionOptions()), default);
            (await run.Should().ThrowAsync<Exception>(detector.GetType().Name)).Which.GetBaseException()
                .Should().Match(e => e is System.Net.Sockets.SocketException || e is NpgsqlException || e is TimeoutException, detector.GetType().Name);
        }
    }
}
