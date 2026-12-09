using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Queries.GetBibleWorkCells;

/// <summary>
/// Plan 18 (BWC-BE): ô việc Bible của một Series, suy ra từ trạng thái mục Bible. Mine = chỉ ô mà vai Series
/// của người gọi làm được. GateBlock không bao giờ là "của tôi" (plan 18 Q-d: chỉ để xem).
/// </summary>
public sealed record GetBibleWorkCellsQuery(Guid SeriesId, Guid UserId, bool Mine = false)
    : IRequest<Result<IReadOnlyList<BibleWorkCellDto>>>;

public sealed class GetBibleWorkCellsQueryHandler
    : IRequestHandler<GetBibleWorkCellsQuery, Result<IReadOnlyList<BibleWorkCellDto>>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IChapterCastGate _castGate;

    public GetBibleWorkCellsQueryHandler(IPanelForgeDbContext db, IChapterCastGate castGate)
    {
        _db = db;
        _castGate = castGate;
    }

    public async Task<Result<IReadOnlyList<BibleWorkCellDto>>> Handle(GetBibleWorkCellsQuery query, CancellationToken ct)
    {
        var series = await _db.Series.AsNoTracking()
            .Where(s => s.Id == query.SeriesId)
            .Select(s => new { s.Id, s.Title, s.WorkspaceId })
            .FirstOrDefaultAsync(ct);
        if (series is null)
            return Result<IReadOnlyList<BibleWorkCellDto>>.Failure("Series không tồn tại.", ResultErrorCodes.NotFound);

        var cells = (await BibleWorkCellBuilder.BuildAsync(_db, [query.SeriesId], query.UserId, ct)).ToList();

        if (!query.Mine)
        {
            // Cùng nguồn với readiness và tab Tiền sản xuất: start blockers của ChapterCastGate.
            var chapters = await _db.Chapters.AsNoTracking()
                .Where(c => c.SeriesId == query.SeriesId
                    && c.Status == ChapterStatus.PreProduction
                    && !c.IsScriptFrozen
                    && c.ScriptStatus != ScriptStatus.Frozen)
                .OrderBy(c => c.ChapterNumber)
                .Select(c => new { c.Id, c.ChapterNumber, c.Title, c.TargetReleaseDate, c.UpdatedAt, c.CreatedAt })
                .ToListAsync(ct);

            foreach (var chapter in chapters)
            {
                var gate = await _castGate.EvaluateStartAsync(chapter.Id, ct);
                if (gate.CanStart) continue;

                cells.Add(new BibleWorkCellDto(
                    Kind: BibleWorkCellKind.GateBlock,
                    IsMine: false,
                    WorkspaceId: series.WorkspaceId,
                    SeriesId: series.Id,
                    SeriesTitle: series.Title,
                    EntryId: null, RevisionId: null, EntryName: null, Category: null, StageName: null,
                    Status: null, VersionNumber: null, ReworkFeedback: null,
                    ConceptEventId: null, ConceptArtistUserId: null, ConceptImageUrl: null,
                    WaitingChapterNumbers: [chapter.ChapterNumber],
                    PanelUsages: [],
                    ChapterId: chapter.Id,
                    ChapterNumber: chapter.ChapterNumber,
                    ChapterTitle: chapter.Title,
                    BlockerCount: gate.Blockers.Select(b => b.BibleEntryId).Distinct().Count(),
                    EarliestWaitingDueDate: chapter.TargetReleaseDate,
                    UpdatedAt: chapter.UpdatedAt ?? chapter.CreatedAt));
            }
        }

        var result = query.Mine ? cells.Where(c => c.IsMine).ToList() : cells;
        return Result<IReadOnlyList<BibleWorkCellDto>>.Success(result);
    }
}

/// <summary>
/// Dựng ô ArtistDesign / EditorLock / WriterComplete cho nhiều Series trong một lượt truy vấn cố định.
/// Dùng chung cho endpoint work-cells và /api/me/work (BWC-BE-MW) để số đếm khớp nhau.
/// </summary>
internal static class BibleWorkCellBuilder
{
    public static async Task<IReadOnlyList<BibleWorkCellDto>> BuildAsync(
        IPanelForgeDbContext db, IReadOnlyCollection<Guid> seriesIds, Guid userId, CancellationToken ct)
    {
        if (seriesIds.Count == 0) return [];

        var seriesInfo = await db.Series.AsNoTracking()
            .Where(s => seriesIds.Contains(s.Id))
            .Select(s => new { s.Id, s.Title, s.WorkspaceId, s.AllowSoloCreatorReview, s.AiImageLevel })
            .ToDictionaryAsync(s => s.Id, ct);

        // Spec D10: quyền chuyên môn theo vai trò trong Series
        var roles = (await db.SeriesMembers.AsNoTracking()
                .Where(m => m.UserId == userId && !m.IsDeleted && seriesIds.Contains(m.SeriesId))
                .Select(m => new { m.SeriesId, m.Role })
                .ToListAsync(ct))
            .Select(m => (m.SeriesId, m.Role))
            .ToHashSet();

        var items = await BibleDesignItems.LoadAsync(db, seriesIds, includeStubs: true, ct);
        var aiSelfLockable = await AiModelSheetSelfLockableAsync(db, items, seriesInfo
            .Where(p => p.Value.AiImageLevel != AiImageLevel.Off).Select(p => p.Key).ToHashSet(), userId, ct);
        var cells = new List<BibleWorkCellDto>();

        foreach (var item in items)
        {
            if (!seriesInfo.TryGetValue(item.SeriesId, out var s)) continue;
            var entry = item.Entry;

            foreach (var stage in item.Stages)
            {
                var rev = stage.Revision;
                BibleWorkCellKind kind;
                bool isMine;
                Guid? assignee = null;

                if (entry.IsStub)
                {
                    kind = BibleWorkCellKind.WriterComplete;
                    isMine = roles.Contains((s.Id, WorkspaceRole.Writer));
                }
                else if (rev!.ReviewStatus is BibleRevisionStatus.Draft or BibleRevisionStatus.ReworkRequired)
                {
                    kind = BibleWorkCellKind.ArtistDesign;
                    // Đã giao thì chỉ là việc của người được giao; chưa giao thì của mọi Artist trong Series.
                    assignee = entry.AssignedArtistFor(rev);
                    isMine = assignee is null ? roles.Contains((s.Id, WorkspaceRole.Artist)) : assignee == userId;
                }
                else if (rev.ReviewStatus == BibleRevisionStatus.ConceptSubmitted && !rev.IsLocked)
                {
                    // Q20 / BR-06: người đã vẽ bản này không tự khoá, trừ khi Series cho phép tự duyệt.
                    kind = BibleWorkCellKind.EditorLock;
                    var drewIt = rev.ArtistUserId == userId;
                    // Plan 19: Model Sheet AI Editor đã dùng thì Editor đó tự khoá được (khớp ConfirmBibleEntryRevision).
                    isMine = roles.Contains((s.Id, WorkspaceRole.Editor))
                        && (!drewIt || s.AllowSoloCreatorReview || aiSelfLockable.Contains(rev.Id));
                }
                else
                {
                    continue;
                }

                cells.Add(new BibleWorkCellDto(
                    Kind: kind,
                    IsMine: isMine,
                    WorkspaceId: s.WorkspaceId,
                    SeriesId: s.Id,
                    SeriesTitle: s.Title,
                    EntryId: entry.Id,
                    RevisionId: rev?.Id,
                    EntryName: entry.Name,
                    Category: entry.Category,
                    StageName: rev?.StageName,
                    Status: rev?.ReviewStatus,
                    VersionNumber: rev?.VersionNumber,
                    ReworkFeedback: rev?.ReworkFeedback,
                    ConceptEventId: kind == BibleWorkCellKind.EditorLock ? rev!.CurrentConceptEventId : null,
                    ConceptArtistUserId: kind == BibleWorkCellKind.EditorLock ? rev!.ArtistUserId : null,
                    ConceptImageUrl: rev?.ConceptImageUrl,
                    WaitingChapterNumbers: stage.WaitingChapterNumbers,
                    PanelUsages: stage.PanelUsages,
                    ChapterId: null,
                    ChapterNumber: null,
                    ChapterTitle: null,
                    BlockerCount: null,
                    EarliestWaitingDueDate: stage.EarliestWaitingDueDate,
                    UpdatedAt: rev?.UpdatedAt ?? rev?.CreatedAt ?? entry.UpdatedAt ?? entry.CreatedAt,
                    AssignedArtistUserId: assignee,
                    AssignmentDueDate: assignee is null ? null : entry.AssignmentDueDateFor(rev)));
            }
        }

        var assigneeIds = cells.Where(c => c.AssignedArtistUserId.HasValue)
            .Select(c => c.AssignedArtistUserId!.Value).Distinct().ToList();
        if (assigneeIds.Count > 0)
        {
            var names = await db.Users.AsNoTracking()
                .Where(u => assigneeIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
            for (var i = 0; i < cells.Count; i++)
            {
                if (cells[i].AssignedArtistUserId is { } id && names.TryGetValue(id, out var name))
                    cells[i] = cells[i] with { AssignedArtistName = name };
            }
        }

        return cells
            .OrderBy(c => c.Kind)
            .ThenByDescending(c => c.Status == BibleRevisionStatus.ReworkRequired)
            .ThenBy(c => c.WaitingChapterNumbers.Count == 0)
            .ThenBy(c => c.WaitingChapterNumbers.Count > 0 ? c.WaitingChapterNumbers[0] : 0)
            .ThenByDescending(c => c.UpdatedAt)
            .ToList();
    }
    /// <summary>
    /// Bản đang chờ khoá mà concept hiện hành là Model Sheet AI do chính userId "Dùng" (Series bật AI): cùng điều kiện
    /// tự khoá với ConfirmBibleEntryRevisionCommand.
    /// </summary>
    private static async Task<HashSet<Guid>> AiModelSheetSelfLockableAsync(
        IPanelForgeDbContext db, IReadOnlyList<BibleDesignEntry> items, HashSet<Guid> aiSeriesIds, Guid userId, CancellationToken ct)
    {
        var candidates = items
            .Where(i => aiSeriesIds.Contains(i.SeriesId))
            .SelectMany(i => i.Stages)
            .Select(st => st.Revision)
            .Where(r => r is { ReviewStatus: BibleRevisionStatus.ConceptSubmitted, IsLocked: false, CurrentConceptEventId: not null }
                && r.ArtistUserId == userId)
            .ToDictionary(r => r!.CurrentConceptEventId!.Value, r => r!.Id);
        if (candidates.Count == 0 || db.AiImageDrafts is null) return [];

        var eventIds = candidates.Keys.ToList();
        var conceptShas = await db.BibleRevisionEvents.AsNoTracking()
            .Where(e => eventIds.Contains(e.Id) && e.AssetSha256 != null)
            .Select(e => new { e.Id, e.AssetSha256 })
            .ToListAsync(ct);
        var shaByRevision = conceptShas.ToDictionary(e => candidates[e.Id], e => e.AssetSha256!);
        if (shaByRevision.Count == 0) return [];

        var revisionIds = shaByRevision.Keys.ToList();
        var usedDrafts = await db.AiImageDrafts.AsNoTracking()
            .Where(d => d.Status == AiImageDraftStatus.Used && d.UsedBibleRevisionId != null
                && revisionIds.Contains(d.UsedBibleRevisionId.Value))
            .Select(d => new { RevisionId = d.UsedBibleRevisionId!.Value, d.Sha256 })
            .ToListAsync(ct);
        return usedDrafts
            .Where(d => shaByRevision.TryGetValue(d.RevisionId, out var sha) && sha == d.Sha256)
            .Select(d => d.RevisionId)
            .ToHashSet();
    }
}
