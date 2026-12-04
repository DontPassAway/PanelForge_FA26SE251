using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Commands.AddBibleEntryRevision;
using PanelForge.Application.Features.Bible.Commands.ConfirmBibleEntryRevision;
using PanelForge.Application.Features.Bible.Commands.SubmitBibleConcept;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.Bible.Queries.GetBibleDesignQueue;
using PanelForge.Application.Features.Bible.Queries.GetPanelBible;
using PanelForge.Application.Features.Chapters.Commands.FreezeScript;
using PanelForge.Application.Features.Chapters.Queries.GetChapterCast;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.ScriptLines.Commands.SaveChapterScript;
using PanelForge.Application.Features.ScriptLines.Models;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Bible;

/// <summary>
/// TASK-41.5 / Q40: luồng thời kỳ nhân vật qua 4 vai, chạy bằng handler thật trên DB in-memory.
/// Writer tạo nháp thời kỳ (theo Panel và theo chương) → Artist được báo, hàng đợi vẽ → Gate 1 chặn →
/// Artist nộp concept → Editor khoá → Producer bắt đầu sản xuất → chương sau kế thừa đúng → Q32 chặn sửa chương đã chạy.
/// </summary>
public class EraFlowScenarioTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IWorkspaceAuthorizationService> _auth = new();
    private readonly ChapterCastInheritanceResolver _resolver;
    private readonly ChapterCastService _castService;
    private readonly ChapterCastGate _castGate;

    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _artistId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _producerId = Guid.NewGuid();

    private readonly Guid _seriesId;
    private readonly BibleEntry _naruto;
    private readonly BibleEntryRevision _defaultV1;
    private readonly Chapter _ch2;
    private readonly Chapter _ch3;

    public EraFlowScenarioTests()
    {
        var workspace = StudioWorkspace.Create("Studio", _producerId);
        var series = Series.Create(workspace.Id, "Ninja", ReadingDirection.RightToLeft);
        _seriesId = series.Id;
        _db.StudioWorkspaces.Add(workspace);
        _db.Series.Add(series);

        foreach (var (userId, role) in new[]
                 {
                     (_writerId, WorkspaceRole.Writer), (_artistId, WorkspaceRole.Artist),
                     (_editorId, WorkspaceRole.Editor), (_producerId, WorkspaceRole.Producer)
                 })
        {
            _db.WorkspaceMembers.Add(WorkspaceMember.Create(workspace.Id, userId, WorkspaceRole.Member));
            _db.SeriesMembers.Add(SeriesMember.Create(series.Id, userId, role));
            _auth.Setup(a => a.GetMemberRoleAsync(userId, workspace.Id, It.IsAny<CancellationToken>())).ReturnsAsync(role);
            _auth.Setup(a => a.GetSeriesMemberRoleAsync(userId, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(role);
            _auth.Setup(a => a.HasSeriesRoleAsync(userId, It.IsAny<Guid>(), It.IsAny<WorkspaceRole[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid _, Guid _, WorkspaceRole[] roles, CancellationToken _) => roles.Contains(role));
        }

        var bible = SeriesBible.Create(series.Id, workspace.Id, "Bible");
        _naruto = bible.AddEntry(BibleEntryCategory.Character, "CHR-01", "Naruto", "Ninja Làng Lá");
        _defaultV1 = _naruto.AddRevision("v1", "{}", "hash-default", authorId: _writerId, isInitialVersion: true, stageName: "Mặc định");
        _defaultV1.SubmitConcept(_artistId, "https://storage/naruto-default.png", "concept", "sha-default");
        _defaultV1.ConfirmCanon(_editorId, _defaultV1.CurrentConceptEventId!.Value);
        _db.SeriesBibles.Add(bible);
        _db.BibleEntries.Add(_naruto);
        _db.BibleEntryRevisions.Add(_defaultV1);

        _ch2 = Chapter.Create(series.Id, 2, "Chương 2");
        _ch3 = Chapter.Create(series.Id, 3, "Chương 3");
        _db.Chapters.AddRange(_ch2, _ch3);
        _db.SaveChanges();

        _resolver = new ChapterCastInheritanceResolver(_db);
        _castService = new ChapterCastService(_db, _resolver);
        _castGate = new ChapterCastGate(_db, _castService, _resolver);
    }

    [Fact]
    public async Task WriterDraftsEras_ArtistDraws_EditorLocks_ProducerStarts_LaterChapterInheritsChapterEraOnly()
    {
        // Ch2: trang 1 Panel 1 và trang 2 Panel 3 có lời thoại Naruto; Ch3 có Naruto ở Panel 1.1.
        var ch2Save = await SaveScriptAsync(_ch2.Id, null, panel23Cast: null);
        var ch3Save = await SaveScriptAsync(_ch3.Id, null, panel23Cast: null, onlyFirstPanel: true);
        ch3Save.IsSuccess.Should().BeTrue();
        (await BindingAsync(_ch2.Id)).BoundRevisionId.Should().Be(_defaultV1.Id);

        // 1. Writer tạo "Lúc nhỏ" cho Panel 2.3 rồi đặt nó qua payload lưu kịch bản.
        var kid = await AddEraHandler().Handle(EraCommand("Lúc nhỏ", "panel"), default);
        kid.IsSuccess.Should().BeTrue(kid.ErrorMessage);
        kid.Value!.ReviewStatus.Should().Be(BibleRevisionStatus.Draft);
        var kidId = kid.Value.Id;
        (await BindingAsync(_ch2.Id)).BoundRevisionId.Should().Be(_defaultV1.Id, "bindTo=panel không đổi bản của chương");

        ch2Save = await SaveScriptAsync(_ch2.Id, ch2Save.Value!.RevisionId, panel23Cast: new ScriptTreeCast(_naruto.Id, kidId));
        ch2Save.IsSuccess.Should().BeTrue(ch2Save.ErrorMessage);
        var panel23 = await PanelAsync(_ch2.Id, 2, 3);
        (await _db.PanelBibleVariants.SingleAsync(v => v.PanelId == panel23.Id)).RevisionId.Should().Be(kidId);

        // 2. Writer tạo "Timeskip" cho cả Ch2: gắn chương trong cùng lệnh, Ch3 chưa chốt kế thừa ngay.
        var timeskip = await AddEraHandler().Handle(EraCommand("Timeskip", "chapter"), default);
        timeskip.IsSuccess.Should().BeTrue(timeskip.ErrorMessage);
        var timeskipId = timeskip.Value!.Id;
        var ch2Binding = await BindingAsync(_ch2.Id);
        ch2Binding.BoundRevisionId.Should().Be(timeskipId);
        ch2Binding.ChosenByWriter.Should().BeTrue();
        (await BindingAsync(_ch3.Id)).BoundRevisionId.Should().Be(timeskipId);

        // 3. Artist của series nhận 2 thông báo, Writer không tự nhận.
        var notifications = await _db.Notifications.Where(n => n.Type == NotificationType.BibleVariantCreated).ToListAsync();
        notifications.Should().HaveCount(2).And.OnlyContain(n => n.UserId == _artistId);
        notifications.Select(n => n.Title).Should().BeEquivalentTo("Cần vẽ tạo hình: Naruto – Lúc nhỏ", "Cần vẽ tạo hình: Naruto – Timeskip");

        // 4. Hàng đợi vẽ: 2 việc, việc "Lúc nhỏ" chỉ ra Panel 2.3 và chờ ở Ch2.
        var queue = (await new GetBibleDesignQueueQueryHandler(_db).Handle(new(_seriesId), default)).Value!;
        var eraItems = queue.Where(q => q.RevisionId == kidId || q.RevisionId == timeskipId).ToList();
        eraItems.Should().HaveCount(2);
        var kidItem = eraItems.Single(q => q.RevisionId == kidId);
        kidItem.PanelUsages.Should().ContainSingle().Which.Should().Be(new DesignQueuePanelUsageDto(2, 2, 3));
        kidItem.WaitingChapterNumbers.Should().Contain(2m);
        eraItems.Single(q => q.RevisionId == timeskipId).PanelUsages.Should().BeEmpty();

        // 5. Bàn vẽ: Panel 2.3 dùng "Lúc nhỏ" (theo Panel), Panel 1.1 dùng "Timeskip" của chương.
        var panelBible = new GetPanelBibleQueryHandler(_db);
        var at23 = (await panelBible.Handle(new(panel23.Id), default)).Value!.Single(e => e.Id == _naruto.Id);
        at23.IsPanelStage.Should().BeTrue();
        at23.EffectiveRevision!.Id.Should().Be(kidId);
        var at11 = (await panelBible.Handle(new((await PanelAsync(_ch2.Id, 1, 1)).Id), default)).Value!.Single(e => e.Id == _naruto.Id);
        at11.IsPanelStage.Should().BeFalse();
        at11.EffectiveRevision!.Id.Should().Be(timeskipId);

        // 6. Writer nộp kịch bản; Gate 1 chặn đúng 2 bản nháp, Producer chưa bắt đầu được.
        var submitScript = new ScriptLifecycleCommandHandler(_db, _auth.Object, _castGate, _castService);
        var submittedScript = await submitScript.Handle(new SubmitScriptCommand(_ch2.Id, _writerId), default);
        submittedScript.IsSuccess.Should().BeTrue(submittedScript.ErrorMessage);
        var gateBefore = await _castGate.EvaluateStartAsync(_ch2.Id);
        gateBefore.CanStart.Should().BeFalse();
        gateBefore.Blockers.Select(b => b.RevisionId).Should().BeEquivalentTo(new Guid?[] { kidId, timeskipId });
        var freeze = new FreezeChapterScriptCommandHandler(_db, _castGate);
        (await freeze.Handle(new(_ch2.Id, _producerId), default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        // 7. Artist nộp concept cho từng thời kỳ; Editor (khác Artist) khoá cả hai.
        var submit = new SubmitBibleConceptCommandHandler(_db, Mock.Of<ISender>(), Mock.Of<IAssetStorage>(), _auth.Object);
        var confirm = new ConfirmBibleEntryRevisionCommandHandler(_db, _resolver);
        foreach (var revisionId in new[] { kidId, timeskipId })
        {
            var submitted = await submit.Handle(new(_seriesId, _naruto.Id, _artistId,
                new SubmitConceptArtRequest(ReferenceImageUrl: $"https://storage/{revisionId}.png", RevisionId: revisionId)), default);
            submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);
            submitted.Value!.ReviewStatus.Should().Be(BibleRevisionStatus.ConceptSubmitted);

            var conceptEventId = (await _db.BibleEntryRevisions.SingleAsync(r => r.Id == revisionId)).CurrentConceptEventId!.Value;
            var locked = await confirm.Handle(new(_seriesId, _naruto.Id, revisionId, _editorId, conceptEventId), default);
            locked.IsSuccess.Should().BeTrue(locked.ErrorMessage);
        }
        (await _db.BibleEntryRevisions.Where(r => r.Id == kidId || r.Id == timeskipId).ToListAsync())
            .Should().OnlyContain(r => r.ReviewStatus == BibleRevisionStatus.CanonLocked);
        (await _db.BibleEntryRevisions.SingleAsync(r => r.Id == _defaultV1.Id)).IsSuperseded.Should().BeFalse("thời kỳ mới không thay bản Mặc định");

        // 8. Producer thấy thời kỳ của chương đã khoá, Gate 1 mở và bắt đầu sản xuất.
        var cast = (await new GetChapterCastQueryHandler(_db, _auth.Object, _castGate).Handle(new(_ch2.Id, _producerId), default)).Value!;
        var narutoCast = cast.Entities.Single(e => e.BibleEntryId == _naruto.Id);
        narutoCast.BoundRevision!.RevisionId.Should().Be(timeskipId);
        narutoCast.BoundRevision.VariantLabel.Should().Be("Timeskip");
        narutoCast.BoundRevision.IsCanonLocked.Should().BeTrue();
        narutoCast.PanelRevisions.Should().ContainSingle(p => p.RevisionId == kidId && p.PageNumber == 2 && p.PanelNumber == 3 && p.IsCanonLocked);
        cast.Gate.CanStart.Should().BeTrue();
        cast.Gate.Blockers.Should().BeEmpty();

        var started = await freeze.Handle(new(_ch2.Id, _producerId), default);
        started.IsSuccess.Should().BeTrue(started.ErrorMessage);
        _ch2.ScriptStatus.Should().Be(ScriptStatus.Frozen);
        _ch2.Status.Should().Be(ChapterStatus.InProduction);

        // 9. Ch3 chưa chốt kế thừa "Timeskip" nhưng không mang bản theo Panel "Lúc nhỏ".
        (await BindingAsync(_ch3.Id)).BoundRevisionId.Should().Be(timeskipId);
        var ch3PanelIds = await _db.Panels.Where(p => p.Page.ChapterId == _ch3.Id).Select(p => p.Id).ToListAsync();
        (await _db.PanelBibleVariants.AnyAsync(v => v.PanelId.HasValue && ch3PanelIds.Contains(v.PanelId.Value))).Should().BeFalse();

        // 10. Q32: Ch2 đã qua Gate 1, tạo thời kỳ gắn Ch2 bị từ chối (HTTP 409) và không để lại bản mồ côi.
        var revisionCount = await _db.BibleEntryRevisions.CountAsync();
        foreach (var bindTo in new[] { "chapter", "panel" })
        {
            var late = await AddEraHandler().Handle(EraCommand("Hokage", bindTo), default);
            late.IsSuccess.Should().BeFalse();
            late.ErrorCode.Should().Be(ResultErrorCodes.ScriptFrozen);
        }
        (await _db.BibleEntryRevisions.CountAsync()).Should().Be(revisionCount);
        (await BindingAsync(_ch2.Id)).BoundRevisionId.Should().Be(timeskipId);
    }

    private AddBibleEntryRevisionCommand EraCommand(string stageName, string bindTo) => new(
        _seriesId,
        _naruto.Id,
        _writerId,
        $"Thời kỳ {stageName}",
        StageName: stageName,
        ChapterId: _ch2.Id,
        IsNewVariant: true,
        Age: "12",
        ArtistNotes: "Ghi chú cho Artist",
        BindTo: bindTo);

    private AddBibleEntryRevisionCommandHandler AddEraHandler() =>
        new(_db, Mock.Of<IAssetStorage>(), _auth.Object, _resolver);

    private async Task<Result<SaveChapterScriptResult>> SaveScriptAsync(
        Guid chapterId, Guid? expectedRevisionId, ScriptTreeCast? panel23Cast, bool onlyFirstPanel = false)
    {
        var existingPanels = await _db.Panels.Include(p => p.Page)
            .Where(p => p.Page.ChapterId == chapterId)
            .ToListAsync();
        Guid? PageId(int page) => existingPanels.FirstOrDefault(p => p.Page.PageNumber == page)?.PageId;
        Guid? PanelId(int page, int panel) =>
            existingPanels.FirstOrDefault(p => p.Page.PageNumber == page && p.PanelNumber == panel)?.Id;
        var lineIds = await _db.ScriptLines.Where(l => l.Scene.ChapterId == chapterId)
            .ToDictionaryAsync(l => l.Text ?? "", l => l.Id);
        ScriptTreeLine Line(string text) =>
            new(lineIds.TryGetValue(text, out var id) ? id : null, ScriptLineKind.Dialogue, "Naruto", text);
        ScriptTreePanel Panel(int page, int number, string? text, IReadOnlyList<ScriptTreeCast>? cast = null) =>
            new(PanelId(page, number), number, $"Panel {page}.{number}", cast, text is null ? [] : [Line(text)]);

        var pages = new List<ScriptTreePage>
        {
            new(PageId(1), 1, [Panel(1, 1, $"Ta là Naruto ({chapterId:N})")])
        };
        if (!onlyFirstPanel)
        {
            pages.Add(new(PageId(2), 2,
            [
                Panel(2, 1, null),
                Panel(2, 2, null),
                Panel(2, 3, "Hồi nhỏ ta cô đơn lắm.", panel23Cast is null ? null : [panel23Cast])
            ]));
        }

        var handler = new SaveChapterScriptCommandHandler(
            _db, _auth.Object, Mock.Of<IPageRepository>(), _castService, new PassThroughUnitOfWork());
        var result = await handler.Handle(
            new SaveChapterScriptCommand(chapterId, _writerId, new ChapterScriptBody(expectedRevisionId, pages)), default);
        if (result.IsSuccess)
        {
            await _castService.RecomputeAsync(chapterId, _writerId);
            await _db.SaveChangesAsync();
        }
        return result;
    }

    private Task<ChapterBibleBinding> BindingAsync(Guid chapterId) =>
        _db.ChapterBibleBindings.SingleAsync(b => b.ChapterId == chapterId && b.BibleEntryId == _naruto.Id);

    private Task<Panel> PanelAsync(Guid chapterId, int pageNumber, int panelNumber) =>
        _db.Panels.SingleAsync(p => p.Page.ChapterId == chapterId && p.Page.PageNumber == pageNumber && p.PanelNumber == panelNumber);
}
