using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Commands.AssignBibleDesign;

/// <summary>
/// Editor giao người vẽ thiết kế cho mục Bible (cả mục) hoặc cho một thời kỳ (revision), chốt 2026-12-05.
/// Người được giao phải là Artist của Series. Cả lô lưu một lần: một dòng lỗi thì không dòng nào được lưu.
/// </summary>
public sealed record AssignBibleDesignCommand(
    Guid SeriesId,
    Guid EditorUserId,
    IReadOnlyList<BibleDesignAssignmentItem> Items
) : IRequest<Result<IReadOnlyList<BibleDesignAssignmentDto>>>;

public sealed class AssignBibleDesignCommandHandler
    : IRequestHandler<AssignBibleDesignCommand, Result<IReadOnlyList<BibleDesignAssignmentDto>>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService? _auth;

    public AssignBibleDesignCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService? auth = null)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<IReadOnlyList<BibleDesignAssignmentDto>>> Handle(
        AssignBibleDesignCommand cmd, CancellationToken ct)
    {
        if (_auth is not null && !await _auth.HasSeriesRoleAsync(cmd.EditorUserId, cmd.SeriesId, [WorkspaceRole.Editor], ct))
            return Fail("Chỉ Editor của Series được giao vẽ thiết kế Bible.", ResultErrorCodes.Forbidden);

        if (cmd.Items.Count == 0)
            return Fail("Danh sách giao việc trống.");
        if (cmd.Items.GroupBy(i => (i.EntryId, i.RevisionId)).Any(g => g.Count() > 1))
            return Fail("Một mục hoặc thời kỳ xuất hiện hai lần trong cùng lô giao việc.");

        var series = await _db.Series.AsNoTracking()
            .Where(s => s.Id == cmd.SeriesId)
            .Select(s => new { s.WorkspaceId, s.Title })
            .FirstOrDefaultAsync(ct);
        var bibleId = await _db.SeriesBibles
            .Where(b => b.SeriesId == cmd.SeriesId)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(ct);
        if (series is null || bibleId is null)
            return Fail($"Series {cmd.SeriesId} không tồn tại hoặc chưa có Series Bible.", ResultErrorCodes.NotFound);

        var artistIds = cmd.Items.Where(i => i.ArtistUserId.HasValue).Select(i => i.ArtistUserId!.Value).Distinct().ToList();
        // Plan 41: người vẽ là thành viên Studio nhận được việc; người từng Duyệt ở Series bị chặn (REVIEWER_LOCKED)
        var assignable = await SeriesCapabilities.AssignableUserIdsAsync(_db, series.WorkspaceId, ct);
        var outsiders = artistIds.Where(id => !assignable.Contains(id)).ToList();
        if (outsiders.Count > 0)
            return Fail($"Người được giao không phải thành viên đang hoạt động của Studio: {string.Join(", ", outsiders)}.");
        foreach (var artistId in artistIds)
            if (await WorkConflictValidator.EnsureCanTakeAsync(_db, cmd.SeriesId, artistId, WorkType.Artwork, cmd.EditorUserId, ct) is { } conflict)
                return conflict.ToFailure<IReadOnlyList<BibleDesignAssignmentDto>>();

        var entryIds = cmd.Items.Select(i => i.EntryId).Distinct().ToList();
        var entries = await _db.BibleEntries
            .Include(e => e.Revisions)
            .Where(e => e.SeriesBibleId == bibleId.Value && entryIds.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, ct);

        var names = await _db.Users.AsNoTracking()
            .Where(u => artistIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var results = new List<BibleDesignAssignmentDto>(cmd.Items.Count);
        var newlyAssigned = new List<(Guid ArtistId, string Label, Guid EntryId)>();

        foreach (var item in cmd.Items)
        {
            if (!entries.TryGetValue(item.EntryId, out var entry))
                return Fail($"Mục BibleEntry {item.EntryId} không tồn tại.", ResultErrorCodes.NotFound);

            Guid? previous;
            string label;
            try
            {
                if (item.RevisionId is { } revisionId)
                {
                    var revision = entry.Revisions.FirstOrDefault(r => r.Id == revisionId);
                    if (revision is null)
                        return Fail($"Thời kỳ {revisionId} không thuộc mục {entry.Name}.", ResultErrorCodes.NotFound);
                    if (entry.IsStub || entry.IsCrowd || !entry.IsVisualDesign)
                        return Fail($"Mục {entry.Name} không cần vẽ thiết kế.", ResultErrorCodes.Conflict);

                    previous = revision.AssignedArtistUserId;
                    revision.SetDesignAssignee(item.ArtistUserId, item.DueDate, cmd.EditorUserId);
                    label = $"{entry.Name} ({revision.StageName})";
                    results.Add(new BibleDesignAssignmentDto(entry.Id, revision.Id, revision.AssignedArtistUserId,
                        Name(names, revision.AssignedArtistUserId), revision.AssignmentDueDate,
                        revision.AssignedById, revision.AssignedAt));
                }
                else
                {
                    previous = entry.AssignedArtistUserId;
                    entry.SetDesignAssignee(item.ArtistUserId, item.DueDate, cmd.EditorUserId);
                    label = entry.Name;
                    results.Add(new BibleDesignAssignmentDto(entry.Id, null, entry.AssignedArtistUserId,
                        Name(names, entry.AssignedArtistUserId), entry.AssignmentDueDate,
                        entry.AssignedById, entry.AssignedAt));
                }
            }
            catch (InvalidOperationException ex)
            {
                return Fail($"{entry.Name}: {ex.Message}", ResultErrorCodes.Conflict);
            }

            entry.UpdatedBy = cmd.EditorUserId.ToString();
            if (item.ArtistUserId is { } artistId && artistId != previous)
                newlyAssigned.Add((artistId, label, entry.Id));

            _db.AuditLogs?.Add(AuditLog.Create(
                action: item.ArtistUserId is null ? "BIBLE_DESIGN_UNASSIGNED" : "BIBLE_DESIGN_ASSIGNED",
                entityName: item.RevisionId is null ? "BibleEntry" : "BibleEntryRevision",
                entityId: (item.RevisionId ?? entry.Id).ToString(),
                workspaceId: series.WorkspaceId,
                userId: cmd.EditorUserId,
                details: JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["bibleEntryId"] = entry.Id,
                    ["revisionId"] = item.RevisionId,
                    ["previousArtistUserId"] = previous,
                    ["artistUserId"] = item.ArtistUserId,
                    ["dueDate"] = item.DueDate?.ToString("yyyy-MM-dd")
                })));
        }

        foreach (var group in newlyAssigned.GroupBy(a => a.ArtistId))
        {
            var items = group.ToList();
            var message = items.Count == 1
                ? $"Bạn được giao vẽ thiết kế \"{items[0].Label}\" trong Series {series.Title}."
                : $"Bạn được giao vẽ thiết kế {items.Count} mục Bible trong Series {series.Title}: {string.Join(", ", items.Select(i => i.Label))}.";
            _db.Notifications.Add(Notification.Create(
                group.Key,
                NotificationType.BibleDesignAssigned,
                "Được giao vẽ thiết kế Bible",
                message,
                seriesId: cmd.SeriesId,
                bibleEntryId: items.Count == 1 ? items[0].EntryId : null));
        }

        await _db.SaveChangesAsync(ct);
        return Result<IReadOnlyList<BibleDesignAssignmentDto>>.Success(results);
    }

    private static string? Name(IReadOnlyDictionary<Guid, string> names, Guid? userId) =>
        userId is { } id && names.TryGetValue(id, out var name) ? name : null;

    private static Result<IReadOnlyList<BibleDesignAssignmentDto>> Fail(string message, string? code = null) =>
        Result<IReadOnlyList<BibleDesignAssignmentDto>>.Failure(message, code);
}
