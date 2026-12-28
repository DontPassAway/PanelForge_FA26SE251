using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

public sealed record ScanAttentionItemsCommand(DateTime? NowUtc = null, Guid? ProducerUserId = null) : IRequest<int>;

public sealed class ScanAttentionItemsCommandHandler(IPanelForgeDbContext db, IEnumerable<IAttentionDetector> detectors,
    IOptions<AttentionOptions> options) : IRequestHandler<ScanAttentionItemsCommand, int>
{
    public async Task<int> Handle(ScanAttentionItemsCommand command, CancellationToken ct)
    {
        var now = command.NowUtc ?? DateTime.UtcNow;
        var ctx = new AttentionScanContext(db, command.ProducerUserId, now, options.Value);
        var activeDetectors = detectors.ToList();
        var kinds = activeDetectors.SelectMany(d => d.Kinds).Distinct().ToArray();
        var open = await db.AttentionItems.Where(i => i.ResolvedAt == null && kinds.Contains(i.Kind) &&
            (command.ProducerUserId == null || ctx.WorkspaceIds.Contains(i.WorkspaceId)))
            .ToDictionaryAsync(i => new AttentionKey(i.Kind, i.SubjectType, i.SubjectId), ct);

        var candidates = new List<AttentionCandidate>();
        foreach (var detector in activeDetectors) candidates.AddRange(await detector.DetectAsync(ctx, ct));

        var sent = 0;
        foreach (var candidate in candidates)
        {
            var key = candidate.Key;
            if (!open.Remove(key, out var item))
            {
                item = AttentionItem.Open(candidate.WorkspaceId, candidate.SeriesId, candidate.ChapterId,
                    key.Kind, key.SubjectType, key.SubjectId, candidate.Severity, now);
                db.AttentionItems.Add(item);
            }
            else if (item.LastNotifiedAt.AddHours(options.Value.RenotifyHours) > now) continue;

            item.MarkNotified(now);
            // SWS-D19: chỉ Critical báo ngay; Warning/Info vào bản tin đầu ngày, cùng luật chống trùng và nhắc lại.
            if (candidate.Severity == AttentionSeverity.Critical)
            {
                if (await db.TrySaveAttentionAsync(item, candidate.Notifications, [], ct)) sent += candidate.Notifications.Count;
            }
            else
            {
                var digest = candidate.Notifications.Select(n => AttentionDigestEntry.Create(candidate.WorkspaceId, n.UserId,
                    key.Kind, n.Title, n.Message, n.ChapterId, n.SeriesId, now)).ToList();
                if (await db.TrySaveAttentionAsync(item, [], digest, ct)) sent += digest.Count;
            }
        }
        foreach (var item in open.Values)
        {
            item.AutoClose(now);
            await db.TrySaveAttentionAsync(item, [], [], ct);
        }
        return sent + await new AttentionDigestSender(db).SendDueAsync(now, ct);
    }
}