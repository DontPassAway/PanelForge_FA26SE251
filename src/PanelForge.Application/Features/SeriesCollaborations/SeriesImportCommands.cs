using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Application.Features.Series.Common;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Collaboration;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.Application.Features.SeriesCollaborations;

/// <summary>
/// Spec V3 §15.1 bước 6: Producer của Studio nhận đề nghị. Trong một giao dịch: tạo Series CoProduced, chép phần chữ của
/// nguyên tác (arc, tuyến, Bible dạng chữ, mọi chương đã có kịch bản lưu), mỗi chương thành v1 Import đã gửi duyệt; Writer vào
/// Studio và ê-kíp Series với vai Writer. Bản gốc không đổi (COL-03).
/// </summary>
public sealed record AcceptSeriesCollaborationCommand(Guid CollaborationId, Guid UserId, ReadingDirection? ReadingDirection)
    : IRequest<Result<SeriesCollaborationDto>>;

/// <summary>Spec V3 §15.1 bước 8 (COL-12): chủ nguyên tác gửi thêm một chương sang Series CoProduced; mỗi chương gửi một lần.</summary>
public sealed record SendChapterToStudioCommand(Guid SourceSeriesId, Guid ChapterId, Guid UserId) : IRequest<Result<SentChapterDto>>;

public sealed record SentChapterDto(Guid StudioSeriesId, Guid StudioChapterId, int VersionNumber);

public sealed class SeriesImportCommandHandlers(
    IPanelForgeDbContext db,
    IPageRepository pageRepository,
    IChapterCastService castService,
    IUnitOfWork unitOfWork,
    AiAgentSettings? aiSettings = null) :
    IRequestHandler<AcceptSeriesCollaborationCommand, Result<SeriesCollaborationDto>>,
    IRequestHandler<SendChapterToStudioCommand, Result<SentChapterDto>>
{
    private const string ImportMessage = "Nhập từ nguyên tác";

    public async Task<Result<SeriesCollaborationDto>> Handle(AcceptSeriesCollaborationCommand cmd, CancellationToken ct)
    {
        if (cmd.ReadingDirection is not { } direction || !Enum.IsDefined(direction))
            return Result<SeriesCollaborationDto>.Failure("Hãy chọn hướng đọc trước khi nhận series.", ResultErrorCodes.Validation);

        var accepted = await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var collaboration = await db.SeriesCollaborations.FirstOrDefaultAsync(c => c.Id == cmd.CollaborationId, token);
            if (collaboration is null
                || !await SeriesCollaborationAccess.IsProducerOfAsync(db, cmd.UserId, collaboration.StudioWorkspaceId, token))
                return Result<SeriesCollaboration>.Failure("Không tìm thấy đề nghị hợp tác.", ResultErrorCodes.NotFound);
            if (collaboration.Status != SeriesCollaborationStatus.Pending)
                return Result<SeriesCollaboration>.Failure("Đề nghị không còn chờ xử lý.", ResultErrorCodes.Conflict);

            await ImportSeriesAsync(collaboration, cmd.UserId, direction, token);
            return Result<SeriesCollaboration>.Success(collaboration);
        }, ct);

        return accepted.IsSuccess
            ? Result<SeriesCollaborationDto>.Success((await SeriesCollaborationAccess.ToDtosAsync(db, [accepted.Value!], ct))[0])
            : Result<SeriesCollaborationDto>.Failure(accepted.ErrorMessage!, accepted.ErrorCode);
    }

    public async Task<Result<SentChapterDto>> Handle(SendChapterToStudioCommand cmd, CancellationToken ct)
    {
        static Result<SentChapterDto> Fail(string message, string code) => Result<SentChapterDto>.Failure(message, code);

        var access = await SeriesCollaborationAccess.OwnedActiveStudioSeriesAsync(db, cmd.SourceSeriesId, cmd.UserId, ct);
        if (!access.IsSuccess) return Fail(access.ErrorMessage!, access.ErrorCode!);
        var targetId = access.Value;

        var chapter = await db.Chapters.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == cmd.ChapterId && c.SeriesId == cmd.SourceSeriesId && c.Status != ChapterStatus.Archived, ct);
        if (chapter is null) return Fail("Không tìm thấy chương.", ResultErrorCodes.NotFound);
        if (await db.Chapters.AnyAsync(c => c.SeriesId == targetId && c.SourceChapterId == chapter.Id, ct))
            return Fail("Chương này đã được gửi sang Studio.", ResultErrorCodes.Conflict);
        if (!await db.ScriptVersions.AnyAsync(v => v.ChapterId == chapter.Id, ct))
            return Fail("Chương chưa có bản kịch bản đã lưu.", ResultErrorCodes.Conflict);
        if (await db.Chapters.AnyAsync(c => c.SeriesId == targetId && c.ChapterNumber == chapter.ChapterNumber, ct))
            return Fail($"Series trong Studio đã có chương {chapter.ChapterNumber}.", ResultErrorCodes.Conflict);

        try
        {
            return await unitOfWork.ExecuteInTransactionAsync(async token =>
            {
                var target = await db.Series.AsNoTracking()
                    .Where(s => s.Id == targetId)
                    .Select(s => new { s.WorkspaceId, BibleId = s.Bible!.Id })
                    .FirstAsync(token);
                var entryMap = await BringUsedEntriesAsync(chapter.Id, cmd.SourceSeriesId, target.BibleId, token);

                var copy = await CopyChapterAsync(chapter, targetId, entryMap, [], token);
                await db.SaveChangesAsync(token);
                var version = await SubmitImportAsync(copy, cmd.UserId, target.WorkspaceId, notify: true, token);
                await db.SaveChangesAsync(token);
                return Result<SentChapterDto>.Success(new SentChapterDto(targetId, copy.Id, version.VersionNumber));
            }, ct);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, "ux_chapters_series_source_chapter")
                                           || DbErrors.IsUniqueViolation(ex, "ix_chapters_series_number"))
        {
            return Fail("Chương này đã được gửi sang Studio.", ResultErrorCodes.Conflict);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, "ix_bible_entries_series_bible_id_normalized_name"))
        {
            return Fail("Series Bible trong Studio vừa thay đổi. Hãy gửi lại.", ResultErrorCodes.Conflict);
        }
    }

    /// <summary>
    /// COL-18: ghép mục Bible của nguyên tác với mục cùng tên trong Studio; mục chương dùng (người nói hoặc liên kết ở dòng)
    /// mà Studio chưa có thì chép phần chữ. Mục Studio đã có giữ nguyên.
    /// </summary>
    private async Task<Dictionary<Guid, Guid>> BringUsedEntriesAsync(
        Guid sourceChapterId, Guid sourceSeriesId, Guid targetBibleId, CancellationToken ct)
    {
        var studioEntries = await db.BibleEntries.AsNoTracking()
            .Where(e => e.SeriesBibleId == targetBibleId)
            .ToDictionaryAsync(e => e.NormalizedName, e => e.Id, ct);
        var sourceEntries = await db.BibleEntries.AsNoTracking()
            .Include(e => e.Revisions)
            .Where(e => e.SeriesBible.SeriesId == sourceSeriesId)
            .ToListAsync(ct);
        var lines = await db.ScriptLines.AsNoTracking().Where(l => l.ChapterId == sourceChapterId).ToListAsync(ct);
        var lineIds = lines.Select(l => l.Id).ToList();
        var linkedIds = (await db.ScriptLineBibleLinks.AsNoTracking()
            .Where(k => lineIds.Contains(k.ScriptLineId)).Select(k => k.BibleEntryId).ToListAsync(ct)).ToHashSet();
        var speakers = SpeakerResolver.ExtractSpeakerCandidates(lines).Select(c => c.NormalizedName).ToHashSet();

        var map = new Dictionary<Guid, Guid>();
        foreach (var entry in sourceEntries)
        {
            if (studioEntries.TryGetValue(entry.NormalizedName, out var existingId))
            {
                map[entry.Id] = existingId;
                continue;
            }
            var isSpeaker = entry.Category == BibleEntryCategory.Character && speakers.Contains(entry.NormalizedName);
            if (!isSpeaker && !linkedIds.Contains(entry.Id)) continue;
            var copy = entry.CopyTextTo(targetBibleId);
            db.BibleEntries.Add(copy);
            map[entry.Id] = copy.Id;
        }
        return map;
    }

    private async Task ImportSeriesAsync(
        SeriesCollaboration collaboration, Guid producerId, ReadingDirection direction, CancellationToken ct)
    {
        var writerId = collaboration.ProposedByUserId;
        var studioId = collaboration.StudioWorkspaceId;
        var source = await db.Series.AsNoTracking().FirstAsync(s => s.Id == collaboration.SourceSeriesId, ct);

        var series = DomainSeries.CreateCoProduced(source, studioId, writerId, direction);
        series.CreatedBy = producerId.ToString();
        var template = await db.PipelineTemplates
            .Include(t => t.Stages)
            .FirstOrDefaultAsync(t => t.Code == SystemFlowPolicy.PipelineTemplateCode && t.IsActive, ct);
        var pipeline = SeriesPipelineFactory.Create(studioId, series.Id, series.Title, series.Format.ToUpperInvariant(), template,
            aiSettings?.DisabledImageTools, colorEnabled: series.ColorMode != SeriesColorMode.Monochrome);
        series.SetPipelineDefinition(pipeline.Id);
        var bible = SeriesBible.Create(series.Id, studioId, $"{series.Title} - Bible", "Nhập từ nguyên tác");
        series.AttachBible(bible);
        db.Series.Add(series);
        db.PipelineDefinitions.Add(pipeline);
        db.SeriesBibles.Add(bible);

        var entryMap = new Dictionary<Guid, Guid>();
        var sourceEntries = await db.BibleEntries.AsNoTracking()
            .Include(e => e.Revisions)
            .Where(e => e.SeriesBible.SeriesId == source.Id)
            .ToListAsync(ct);
        foreach (var entry in sourceEntries)
        {
            var copy = entry.CopyTextTo(bible.Id);
            db.BibleEntries.Add(copy);
            entryMap[entry.Id] = copy.Id;
        }

        var sourceChapters = await SeriesCollaborationAccess.ImportableChapters(db).AsNoTracking()
            .Where(c => c.SeriesId == source.Id)
            .OrderBy(c => c.ChapterNumber)
            .ToListAsync(ct);
        var copies = new Dictionary<Guid, Chapter>();
        var lineMap = new Dictionary<Guid, Guid>();
        foreach (var chapter in sourceChapters)
            copies[chapter.Id] = await CopyChapterAsync(chapter, series.Id, entryMap, lineMap, ct);
        var chapterMap = copies.ToDictionary(c => c.Key, c => c.Value.Id);

        var arcs = await db.StoryArcs.AsNoTracking().Where(a => a.SeriesId == source.Id).ToListAsync(ct);
        var arcIds = arcs.Select(a => a.Id).ToList();
        var arcChapters = await db.StoryArcChapters.AsNoTracking().Where(x => arcIds.Contains(x.StoryArcId)).ToListAsync(ct);
        foreach (var arc in arcs)
        {
            var copy = arc.CopyTo(series.Id);
            db.StoryArcs.Add(copy);
            foreach (var link in arcChapters.Where(x => x.StoryArcId == arc.Id && copies.ContainsKey(x.ChapterId)))
                db.StoryArcChapters.Add(copy.Link(copies[link.ChapterId]));
        }

        var threads = await db.PlotThreads.AsNoTracking().Include(t => t.Beats).Where(t => t.SeriesId == source.Id).ToListAsync(ct);
        var threadIds = threads.Select(t => t.Id).ToList();
        var threadEntries = await db.PlotThreadEntryLinks.AsNoTracking().Where(x => threadIds.Contains(x.ThreadId)).ToListAsync(ct);
        foreach (var thread in threads)
        {
            if (thread.CopyTo(series.Id, chapterMap, lineMap) is not { } copy) continue;
            db.PlotThreads.Add(copy);
            foreach (var link in threadEntries.Where(x => x.ThreadId == thread.Id && entryMap.ContainsKey(x.BibleEntryId)))
                db.PlotThreadEntryLinks.Add(new PlotThreadEntryLink(copy.Id, entryMap[link.BibleEntryId]));
        }

        var member = await db.WorkspaceMembers.IgnoreQueryFilters()
            .Where(m => m.WorkspaceId == studioId && m.UserId == writerId)
            .OrderBy(m => m.IsDeleted)
            .FirstOrDefaultAsync(ct);
        if (member is null)
            db.WorkspaceMembers.Add(WorkspaceMember.Create(studioId, writerId, WorkspaceRole.Member));
        else if (member.IsDeleted || member.Status != WorkspaceMemberStatus.Active)
            member.Reactivate(WorkspaceRole.Member);
        // Plan 41 (COL-16/17): Writer vào Studio là Member, giữ khe Kịch bản của Series mang vào
        db.SeriesWorkSlots.Add(SeriesWorkSlot.Create(series.Id, writerId, WorkType.Script, isDefault: true, writerId));

        // Bản chụp kịch bản đọc từ DB nên phải lưu cấu trúc đã chép trước khi tạo v1
        await db.SaveChangesAsync(ct);
        foreach (var copy in copies.Values)
            await SubmitImportAsync(copy, writerId, studioId, notify: false, ct);

        collaboration.Accept(producerId, series.Id);
        db.AuditLogs.Add(AuditLog.Create(
            action: "SERIES_COLLABORATION_ACCEPTED",
            entityName: nameof(SeriesCollaboration),
            entityId: collaboration.Id.ToString(),
            workspaceId: studioId,
            userId: producerId,
            details: $"Nhập Series \"{source.Title}\" ({source.Id}) thành Series {series.Id}, {copies.Count} chương."));
        db.Notifications.Add(Notification.Create(writerId, NotificationType.CollaborationAccepted,
            "Đề nghị hợp tác được chấp nhận", $"Studio đã nhận sản xuất \"{source.Title}\". Các chương đã vào Studio chờ duyệt.",
            seriesId: series.Id));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Chép chương với Trang, Panel (khung, chỉ dẫn) và dòng kịch bản; không chép ảnh. Liên kết Bible theo <paramref name="entryMap"/>.</summary>
    private async Task<Chapter> CopyChapterAsync(
        Chapter source, Guid seriesId, IReadOnlyDictionary<Guid, Guid> entryMap, Dictionary<Guid, Guid> lineMap, CancellationToken ct)
    {
        var copy = source.CopyTo(seriesId);
        db.Chapters.Add(copy);

        var pages = await db.Pages.AsNoTracking().Where(p => p.ChapterId == source.Id).OrderBy(p => p.PageNumber).ToListAsync(ct);
        var pageIds = pages.Select(p => p.Id).ToList();
        var panels = await db.Panels.AsNoTracking().Where(p => pageIds.Contains(p.PageId)).ToListAsync(ct);
        var panelMap = new Dictionary<Guid, Guid>();
        foreach (var page in pages)
        {
            var pageCopy = Page.CreateNew(copy.Id, page.PageNumber, page.LayoutFormat, page.WidthPx, page.HeightPx, page.Dpi);
            await pageRepository.SaveAsync(pageCopy, ct);
            db.Pages.Add(pageCopy);
            foreach (var panel in panels.Where(p => p.PageId == page.Id))
            {
                var panelCopy = Panel.Create(pageCopy.Id, panel.PanelNumber, panel.ReadingOrder, panel.BoundingBox, panel.Direction);
                db.Panels.Add(panelCopy);
                panelMap[panel.Id] = panelCopy.Id;
            }
        }

        var lines = await db.ScriptLines.AsNoTracking().Where(l => l.ChapterId == source.Id).ToListAsync(ct);
        foreach (var line in lines)
        {
            var lineCopy = line.CopyTo(copy.Id, line.PanelId is { } p && panelMap.TryGetValue(p, out var mapped) ? mapped : null);
            db.ScriptLines.Add(lineCopy);
            lineMap[line.Id] = lineCopy.Id;
        }

        var lineIds = lines.Select(l => l.Id).ToList();
        var links = await db.ScriptLineBibleLinks.AsNoTracking().Where(k => lineIds.Contains(k.ScriptLineId)).ToListAsync(ct);
        foreach (var link in links.Where(k => entryMap.ContainsKey(k.BibleEntryId)))
            db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(lineMap[link.ScriptLineId], entryMap[link.BibleEntryId], link.SurfaceText));
        return copy;
    }

    /// <summary>v1 Import rồi gửi duyệt như Writer bấm Gửi (InReview, LastSubmittedVersionId = v1) để Editor góp ý và Gate 1 chạy được.</summary>
    private async Task<ScriptVersion> SubmitImportAsync(Chapter chapter, Guid writerId, Guid workspaceId, bool notify, CancellationToken ct)
    {
        var version = await ScriptSnapshotBuilder.CommitAsync(db, chapter.Id, writerId, ImportMessage, ct, castService,
            ScriptVersionSource.Import);
        if (await ScriptSubmitRules.ApplySubmitAsync(db, chapter, version, writerId, workspaceId, ct, notify) is { } error)
            throw new InvalidOperationException(error.Message);
        return version;
    }
}
