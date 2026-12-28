using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Features.Workspaces.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

public sealed record AttentionKey(AttentionKind Kind, string SubjectType, Guid SubjectId);
public sealed record AttentionCandidate(AttentionKey Key, Guid WorkspaceId, Guid? SeriesId, Guid? ChapterId,
    AttentionSeverity Severity, IReadOnlyList<Notification> Notifications);

public interface IAttentionDetector
{
    IReadOnlyList<AttentionKind> Kinds { get; }
    Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct);
}

public sealed class AttentionChapter
{
    public Guid Id { get; init; }
    public Guid SeriesId { get; init; }
    public Guid WorkspaceId { get; init; }
    public decimal Number { get; init; }
    public SlaPreset SlaPreset { get; init; }
}

public sealed class AttentionScanContext(IPanelForgeDbContext db, Guid? producerId, DateTime now, AttentionOptions options)
{
    public DateTime Now { get; } = now;
    public AttentionOptions Options { get; } = options;
    public bool IsPlatformScan => producerId == null;
    public DateTime DueThrough => Now.AddHours(Options.LeadHours);

    public AttentionThresholds Thresholds(SlaPreset preset) => AttentionThresholds.For(preset, Options);
    public int MinReviewLockHours => Math.Min(Options.ReviewLockHours, 8);
    public int MinReviewQueueHours => Math.Min(Options.ReviewQueueHours, 12);

    private List<Guid>? admins;
    public async Task<IReadOnlyList<Guid>> AdminsAsync(CancellationToken ct) =>
        admins ??= await db.Users.Where(u => u.Role == SystemRole.Admin && u.IsActive)
            .Select(u => u.Id).ToListAsync(ct);
    public IQueryable<Guid> WorkspaceIds => db.StudioWorkspaces.Where(w => producerId == null ||
        w.OwnerId == producerId || db.WorkspaceMembers.Any(m => m.WorkspaceId == w.Id && m.UserId == producerId
            && m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active)).Select(w => w.Id);

    public IQueryable<Domain.Entities.Content.Series> Series => db.Series.Where(s => WorkspaceIds.Contains(s.WorkspaceId));

    public IQueryable<AttentionChapter> ProductionChapters =>
        from chapter in db.Chapters
        join series in Series on chapter.SeriesId equals series.Id
        where chapter.Status == ChapterStatus.InProduction
        select new AttentionChapter { Id = chapter.Id, SeriesId = series.Id, WorkspaceId = series.WorkspaceId, Number = chapter.ChapterNumber, SlaPreset = series.SlaPreset };

    private readonly Dictionary<Guid, StudioCalendar> calendars = [];
    public async Task<StudioCalendar> CalendarAsync(Guid workspaceId, CancellationToken ct)
    {
        if (!calendars.TryGetValue(workspaceId, out var calendar))
            calendars.Add(workspaceId, calendar = await StudioCalendar.LoadAsync(db, workspaceId, ct));
        return calendar;
    }

    /// <summary>SWS-D18: số giờ chờ tính theo ngày làm việc của Studio, cuối tuần và ngày nghỉ không cộng giờ.</summary>
    public async Task<bool> WaitedHoursAsync(Guid workspaceId, DateTime since, int hours, CancellationToken ct) =>
        (await CalendarAsync(workspaceId, ct)).WorkingHoursBetween(since, Now) >= hours;

    private readonly Dictionary<Guid, List<Guid>> producers = [];
    public async Task<List<Guid>> ProducersAsync(Guid workspaceId, CancellationToken ct)
    {
        if (!producers.TryGetValue(workspaceId, out var users))
        {
            users = await db.WorkspaceMembers.Where(m => m.WorkspaceId == workspaceId &&
                m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active).Select(m => m.UserId)
                .Union(db.StudioWorkspaces.Where(w => w.Id == workspaceId).Select(w => w.OwnerId)).ToListAsync(ct);
            producers.Add(workspaceId, users);
        }
        return users;
    }

    private readonly Dictionary<Guid, HashSet<Guid>> activeUsers = [];
    /// <summary>Người còn làm việc được trong Series; người ngoài tập này không nhận nhắc (UHC-P5).</summary>
    public async Task<HashSet<Guid>> ActiveUsersAsync(Guid workspaceId, Guid seriesId, CancellationToken ct)
    {
        if (!activeUsers.TryGetValue(seriesId, out var users))
            activeUsers.Add(seriesId, users = await SeriesCapabilities.ActiveUserIdsAsync(db, workspaceId, ct));
        return users;
    }

    /// <summary>UHC-S2: bài chờ duyệt quá N giờ thì nhắc người duyệt, quá 2N thì thêm Producer.</summary>
    public async Task<IReadOnlyList<Guid>> ReviewQueueRecipientsAsync(Guid workspaceId, Guid seriesId, Guid? submitterId,
        DateTime waitingSince, CancellationToken ct, int? reviewQueueHours = null)
    {
        var users = await AssignmentRules.ReviewerUserIdsAsync(db, workspaceId, seriesId, submitterId ?? Guid.Empty, ct);
        var hours = reviewQueueHours ?? Options.ReviewQueueHours;
        if (await WaitedHoursAsync(workspaceId, waitingSince, 2 * hours, ct)) users.AddRange(await ProducersAsync(workspaceId, ct));
        return users.Distinct().ToList();
    }
}