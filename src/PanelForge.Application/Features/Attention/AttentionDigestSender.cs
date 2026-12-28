using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Workspaces.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

/// <summary>
/// SWS-D19: gom nhắc việc không gấp thành một bản tin mỗi người mỗi ngày làm việc, từ <c>DigestHour</c> giờ Studio.
/// Ngày nghỉ và cuối tuần bị bỏ (SWS-D18) không gửi; mục dồn sang ngày làm việc sau.
/// </summary>
public sealed class AttentionDigestSender(IPanelForgeDbContext db)
{
    public const int MaxLines = 8;

    public async Task<int> SendDueAsync(DateTime now, CancellationToken ct)
    {
        var pending = await db.AttentionDigestEntries.Where(e => e.SentAt == null).ToListAsync(ct);
        if (pending.Count == 0) return 0;

        var sent = 0;
        foreach (var studio in pending.GroupBy(e => e.WorkspaceId))
        {
            var digestHour = await db.StudioWorkspaces.AsNoTracking().Where(w => w.Id == studio.Key)
                .Select(w => (int?)w.DigestHour).FirstOrDefaultAsync(ct);
            if (digestHour is not { } hour) continue;
            var calendar = await StudioCalendar.LoadAsync(db, studio.Key, ct);
            var today = calendar.LocalDate(now);
            var cutoff = calendar.ToUtc(today, new TimeOnly(hour, 0));
            if (!calendar.IsWorkday(today) || now < cutoff) continue;

            var dayStart = calendar.ToUtc(today, TimeOnly.MinValue);
            var users = studio.Select(e => e.UserId).Distinct().ToList();
            var sentToday = await db.AttentionDigestEntries.AsNoTracking()
                .Where(e => e.WorkspaceId == studio.Key && users.Contains(e.UserId) && e.SentAt >= dayStart)
                .Select(e => e.UserId).Distinct().ToListAsync(ct);

            foreach (var user in studio.Where(e => e.CreatedAt < cutoff && !sentToday.Contains(e.UserId)).GroupBy(e => e.UserId))
            {
                var entries = user.OrderByDescending(e => e.CreatedAt).ToList();
                var lines = entries.Take(MaxLines).Select(e => e.Title).ToList();
                if (entries.Count > MaxLines) lines.Add($"Và {entries.Count - MaxLines} mục khác");
                db.Notifications.Add(Notification.Create(user.Key, NotificationType.AttentionDigest,
                    $"Việc cần xem hôm nay: {entries.Count} mục", string.Join('\n', lines)));
                foreach (var entry in entries) entry.MarkSent(now);
                sent++;
            }
        }
        if (sent > 0) await db.SaveChangesAsync(ct);
        return sent;
    }
}
