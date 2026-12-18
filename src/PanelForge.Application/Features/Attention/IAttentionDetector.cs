using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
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
}

public sealed class AttentionScanContext(IPanelForgeDbContext db, Guid? producerId, DateTime now, AttentionOptions options)
{
    public DateTime Now { get; } = now;
    public AttentionOptions Options { get; } = options;
    public bool IsPlatformScan => producerId == null;
    public DateTime DueThrough => Now.AddHours(Options.LeadHours);

    private readonly HashSet<AttentionKind> skipAutoClose = [];
    public void SkipAutoClose(IReadOnlyList<AttentionKind> kinds) { foreach (var k in kinds) skipAutoClose.Add(k); }
    public bool ShouldSkipAutoClose(AttentionKind kind) => skipAutoClose.Contains(kind);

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
        select new AttentionChapter { Id = chapter.Id, SeriesId = series.Id, WorkspaceId = series.WorkspaceId, Number = chapter.ChapterNumber };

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
}