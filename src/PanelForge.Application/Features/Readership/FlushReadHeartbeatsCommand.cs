using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Catalog;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Readership;

/// <summary>
/// RDR-02: ghi một lô beacon xuống DB — gộp theo (chương, phiên) vào <see cref="ChapterReadSession"/> rồi tính lại
/// <see cref="ChapterReadershipMetric"/> cho các ấn bản bị đụng tới. Beacon của chương chưa phát hành hoặc ấn bản
/// ngôn ngữ chưa phát hành bị bỏ. Trả số phiên đã tạo/cập nhật.
/// </summary>
public sealed record FlushReadHeartbeatsCommand(IReadOnlyList<ReadHeartbeat> Heartbeats) : IRequest<int>;

public sealed class FlushReadHeartbeatsCommandHandler : IRequestHandler<FlushReadHeartbeatsCommand, int>
{
    private readonly IPanelForgeDbContext _db;

    public FlushReadHeartbeatsCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<int> Handle(FlushReadHeartbeatsCommand cmd, CancellationToken ct)
    {
        if (cmd.Heartbeats.Count == 0) return 0;
        var now = DateTime.UtcNow;

        var chapterIds = cmd.Heartbeats.Select(h => h.ChapterId).Distinct().ToList();
        var chapters = await _db.Chapters.AsNoTracking()
            .Where(c => chapterIds.Contains(c.Id) && c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now)
            .Select(c => new { c.Id, c.SeriesId })
            .ToDictionaryAsync(c => c.Id, c => c.SeriesId, ct);

        var languages = new Dictionary<Guid, IReadOnlyCollection<string>>();
        foreach (var id in chapters.Keys)
            languages[id] = await ChapterReadAccess.AvailableLanguagesAsync(_db, id, ct, now);

        var valid = cmd.Heartbeats
            .Where(h => chapters.ContainsKey(h.ChapterId) && languages[h.ChapterId].Contains(h.Language))
            .ToList();
        if (valid.Count == 0) return 0;

        var keys = valid.Select(h => h.SessionKey).Distinct().ToList();
        var validChapterIds = valid.Select(h => h.ChapterId).Distinct().ToList();
        var existing = await _db.ChapterReadSessions
            .Where(s => validChapterIds.Contains(s.ChapterId) && keys.Contains(s.SessionKey))
            .ToListAsync(ct);
        var sessions = existing.ToDictionary(s => (s.ChapterId, s.SessionKey));

        var touched = new HashSet<(Guid ChapterId, string Language)>();
        foreach (var h in valid.OrderBy(h => h.ReceivedAt))
        {
            if (!sessions.TryGetValue((h.ChapterId, h.SessionKey), out var session))
            {
                session = ChapterReadSession.Start(
                    h.ChapterId, chapters[h.ChapterId], h.SessionKey, h.ViewerKey, h.Language, h.Platform, h.ReceivedAt);
                _db.ChapterReadSessions.Add(session);
                sessions[(h.ChapterId, h.SessionKey)] = session;
            }
            session.Apply(h.PageIndex, h.DwellSeconds, h.Completed, h.ReceivedAt);
            touched.Add((session.ChapterId, session.Language));
        }

        await _db.SaveChangesAsync(ct);
        await ReadershipMetrics.RefreshAsync(_db, touched, ct);
        return valid.Select(h => (h.ChapterId, h.SessionKey)).Distinct().Count();
    }
}
