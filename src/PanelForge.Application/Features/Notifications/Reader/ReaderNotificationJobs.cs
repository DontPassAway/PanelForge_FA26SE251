using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Payments.Queries.GetMyWalletOrders;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Notifications.Reader;

// ─── Tập mới cho người theo dõi ──────────────────────────────────────────────

/// <summary>
/// TASK-43: thông báo Tập mới cho người theo dõi khi ấn bản họ đọc của một chương lên Catalog. Chạy định kỳ (chương và
/// bản dịch có thể hẹn giờ phát hành nên không phát lúc bấm duyệt). Idempotent: mỗi người nhận mỗi chương tối đa một lần.
/// Ngôn ngữ của người theo dõi = ngôn ngữ họ đọc bộ đó gần nhất, chưa đọc thì bản gốc. Chỉ báo tập lên sau lúc theo dõi
/// và trong <see cref="Lookback"/> gần nhất; tôn trọng tùy chọn Tập mới và danh sách bộ tắt thông báo.
/// </summary>
public sealed record SendNewEpisodeNotificationsCommand(DateTime? Now = null) : IRequest<int>;

public sealed class SendNewEpisodeNotificationsCommandHandler : IRequestHandler<SendNewEpisodeNotificationsCommand, int>
{
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(3);

    private readonly IPanelForgeDbContext _db;

    public SendNewEpisodeNotificationsCommandHandler(IPanelForgeDbContext db) => _db = db;

    private sealed record Release(Guid ChapterId, Guid SeriesId, string SeriesTitle, decimal Number, string? Title, string Language, DateTime LiveAt);

    public async Task<int> Handle(SendNewEpisodeNotificationsCommand command, CancellationToken ct)
    {
        var now = command.Now ?? DateTime.UtcNow;
        var since = now - Lookback;

        var originals = await _db.Chapters.AsNoTracking()
            .Where(c => c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt > since && c.PublishedAt <= now)
            .Select(c => new { c.Id, c.SeriesId, SeriesTitle = c.Series.Title, c.ChapterNumber, c.Title, c.PublishedAt, c.Series.OriginalLanguage })
            .ToListAsync(ct);
        var translated = await _db.ChapterEditions.AsNoTracking()
            .Where(e => !e.IsDeleted && e.Status == EditionStatus.Published
                        && e.Chapter.Status == ChapterStatus.HandedOffAndPublished && e.Chapter.PublishedAt <= now
                        && (e.PublishedAt == null || e.PublishedAt <= now)
                        && (e.PublishedAt > since || e.Chapter.PublishedAt > since))
            .Select(e => new
            {
                e.ChapterId, e.Chapter.SeriesId, SeriesTitle = e.Chapter.Series.Title, e.Chapter.ChapterNumber, e.Chapter.Title,
                ChapterPublishedAt = e.Chapter.PublishedAt, e.PublishedAt, e.LanguageCode, e.Chapter.Series.OriginalLanguage
            })
            .ToListAsync(ct);

        // Ngôn ngữ gốc của từng bộ, để biết người chưa đọc thì nhận bản nào.
        var originalOf = new Dictionary<Guid, string>();
        foreach (var c in originals) originalOf[c.SeriesId] = ContentLanguages.Normalize(c.OriginalLanguage) ?? ContentLanguages.Original;
        foreach (var e in translated) originalOf[e.SeriesId] = ContentLanguages.Normalize(e.OriginalLanguage) ?? ContentLanguages.Original;

        var releases = originals
            .Select(c => new Release(c.Id, c.SeriesId, c.SeriesTitle, c.ChapterNumber, c.Title, originalOf[c.SeriesId], c.PublishedAt!.Value))
            .ToList();
        foreach (var e in translated)
        {
            var language = ContentLanguages.Normalize(e.LanguageCode) ?? e.LanguageCode.Trim().ToLowerInvariant();
            if (language == originalOf[e.SeriesId]) continue; // bản gốc đã tính theo chương
            // Ấn bản dịch lên Catalog khi cả chương và ấn bản đều đã tới giờ.
            var liveAt = e.PublishedAt is { } p && p > e.ChapterPublishedAt!.Value ? p : e.ChapterPublishedAt!.Value;
            if (liveAt > since)
                releases.Add(new Release(e.ChapterId, e.SeriesId, e.SeriesTitle, e.ChapterNumber, e.Title, language, liveAt));
        }
        if (releases.Count == 0) return 0;

        var seriesIds = releases.Select(r => r.SeriesId).Distinct().ToList();
        var followers = await _db.ReaderLibraryItems.AsNoTracking()
            .Where(i => i.List == ReaderLibraryList.Following && seriesIds.Contains(i.SeriesId))
            .Select(i => new { i.UserId, i.SeriesId, i.CreatedAt })
            .ToListAsync(ct);
        if (followers.Count == 0) return 0;

        var userIds = followers.Select(f => f.UserId).Distinct().ToList();
        var languages = (await _db.ReaderReadingProgress.AsNoTracking()
                .Where(p => userIds.Contains(p.UserId) && seriesIds.Contains(p.SeriesId))
                .Select(p => new { p.UserId, p.SeriesId, p.Language })
                .ToListAsync(ct))
            .ToDictionary(p => (p.UserId, p.SeriesId), p => ContentLanguages.Normalize(p.Language));
        var prefs = await _db.ReaderNotificationPreferences.AsNoTracking()
            .Where(p => userIds.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId, ct);
        var chapterIds = releases.Select(r => r.ChapterId).Distinct().ToList();
        var already = (await _db.Notifications.AsNoTracking().IgnoreQueryFilters()
                .Where(n => n.Type == NotificationType.NewEpisode && n.ChapterId != null
                            && chapterIds.Contains(n.ChapterId.Value) && userIds.Contains(n.UserId))
                .Select(n => new { n.UserId, ChapterId = n.ChapterId!.Value })
                .ToListAsync(ct))
            .Select(x => (x.UserId, x.ChapterId))
            .ToHashSet();

        var bySeries = releases.ToLookup(r => r.SeriesId);
        var created = 0;
        foreach (var f in followers)
        {
            prefs.TryGetValue(f.UserId, out var pref);
            if (!ReaderNotifications.Allows(pref, NotificationType.NewEpisode)) continue;
            if (pref is not null && pref.MutedSeriesIds.Contains(f.SeriesId)) continue;

            var seriesReleases = bySeries[f.SeriesId].ToList();
            var language = languages.GetValueOrDefault((f.UserId, f.SeriesId)) ?? originalOf[f.SeriesId];

            foreach (var r in seriesReleases.Where(r => string.Equals(r.Language, language, StringComparison.OrdinalIgnoreCase)))
            {
                if (r.LiveAt < f.CreatedAt || !already.Add((f.UserId, r.ChapterId))) continue;
                var episode = $"Tập {r.Number:0.##}" + (string.IsNullOrWhiteSpace(r.Title) ? "" : $": {r.Title}");
                _db.Notifications.Add(Notification.Create(f.UserId, NotificationType.NewEpisode, r.SeriesTitle,
                    $"{episode} đã lên.", chapterId: r.ChapterId, seriesId: r.SeriesId, language: r.Language));
                created++;
            }
        }

        if (created > 0) await _db.SaveChangesAsync(ct);
        return created;
    }
}

// ─── Đơn nạp VietQR quá hạn ──────────────────────────────────────────────────

/// <summary>
/// TASK-43: đơn nạp Ví VietQR còn Pending quá hạn thanh toán (<see cref="GetMyWalletOrdersQueryHandler.PendingValidFor"/>)
/// chuyển Expired và báo độc giả. Tiền đến muộn vẫn được duyệt: webhook SePay mở lại đơn Expired.
/// </summary>
public sealed record ExpireStaleTopupsCommand(DateTime? Now = null) : IRequest<int>;

public sealed class ExpireStaleTopupsCommandHandler : IRequestHandler<ExpireStaleTopupsCommand, int>
{
    private const int BatchSize = 200;
    private readonly IPanelForgeDbContext _db;

    public ExpireStaleTopupsCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<int> Handle(ExpireStaleTopupsCommand command, CancellationToken ct)
    {
        var deadline = (command.Now ?? DateTime.UtcNow) - GetMyWalletOrdersQueryHandler.PendingValidFor;
        var stale = await _db.PaymentTransactions
            .Where(t => t.Type == PaymentTransactionType.Topup && t.Status == PaymentTransactionStatus.Pending
                        && t.QrImageUrl != "" && t.CreatedAt < deadline)
            .OrderBy(t => t.CreatedAt)
            .Take(BatchSize)
            .ToListAsync(ct);
        foreach (var tx in stale)
        {
            tx.Expire();
            if (ReaderNotifications.ForWallet(tx) is { } n) _db.Notifications.Add(n);
        }
        if (stale.Count > 0) await _db.SaveChangesAsync(ct);
        return stale.Count;
    }
}

// ─── Gửi push ────────────────────────────────────────────────────────────────

/// <summary>
/// TASK-43: gửi push cho thông báo độc giả chưa xử lý. Bỏ qua (không gửi lại) khi nhóm bị tắt, đã đọc, đã xóa,
/// không có thiết bị hoặc đã quá <see cref="MaxAge"/>. Đang giờ yên lặng thì để lại cho chu kỳ sau.
/// </summary>
public sealed record DispatchPushNotificationsCommand(DateTime? Now = null) : IRequest<int>;

public sealed class DispatchPushNotificationsCommandHandler : IRequestHandler<DispatchPushNotificationsCommand, int>
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);
    private const int BatchSize = 200;

    private readonly IPanelForgeDbContext _db;
    private readonly IPushSender _sender;
    private readonly ILogger<DispatchPushNotificationsCommandHandler> _logger;

    public DispatchPushNotificationsCommandHandler(IPanelForgeDbContext db, IPushSender sender,
        ILogger<DispatchPushNotificationsCommandHandler> logger)
    {
        _db = db;
        _sender = sender;
        _logger = logger;
    }

    public async Task<int> Handle(DispatchPushNotificationsCommand command, CancellationToken ct)
    {
        if (!_sender.IsEnabled) return 0;
        var now = command.Now ?? DateTime.UtcNow;
        var types = ReaderNotifications.PushTypes.ToList();

        var pending = await _db.Notifications.IgnoreQueryFilters()
            .Where(n => n.PushHandledAt == null && types.Contains(n.Type))
            .OrderBy(n => n.CreatedAt)
            .Take(BatchSize)
            .ToListAsync(ct);
        if (pending.Count == 0) return 0;

        var userIds = pending.Select(n => n.UserId).Distinct().ToList();
        var prefs = await _db.ReaderNotificationPreferences.AsNoTracking()
            .Where(p => userIds.Contains(p.UserId)).ToDictionaryAsync(p => p.UserId, ct);
        var devices = await _db.PushDevices.Where(d => userIds.Contains(d.UserId)).ToListAsync(ct);
        var tokensByUser = devices.ToLookup(d => d.UserId, d => d.Token);

        var sent = 0;
        var invalid = new HashSet<string>();
        foreach (var n in pending)
        {
            prefs.TryGetValue(n.UserId, out var pref);
            var tokens = tokensByUser[n.UserId].Where(t => !invalid.Contains(t)).ToList();
            if (n.IsDeleted || n.ReadAt != null || now - n.CreatedAt > MaxAge
                || !ReaderNotifications.Allows(pref, n.Type) || tokens.Count == 0)
            {
                n.MarkPushHandled(now);
                continue;
            }
            if (pref is not null && pref.IsQuietAt(LocalMinute(now, pref.TimeZone))) continue;

            try
            {
                var result = await _sender.SendAsync(tokens, new PushMessage(n.Title, n.Message, ReaderNotifications.PushData(n)), ct);
                invalid.UnionWith(result.InvalidTokens);
                sent += result.SuccessCount > 0 ? 1 : 0;
                n.MarkPushHandled(now);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Lỗi mạng / FCM tạm thời: để lại cho chu kỳ sau (quá MaxAge thì tự bỏ).
                _logger.LogWarning(ex, "Gửi push cho thông báo {NotificationId} lỗi; thử lại ở chu kỳ sau.", n.Id);
            }
        }

        if (invalid.Count > 0) _db.PushDevices.RemoveRange(devices.Where(d => invalid.Contains(d.Token)));
        await _db.SaveChangesAsync(ct);
        return sent;
    }

    /// <summary>Phút trong ngày theo múi giờ của người dùng; múi giờ không hợp lệ thì dùng giờ Việt Nam (UTC+7).</summary>
    public static int LocalMinute(DateTime utcNow, string timeZone)
    {
        DateTime local;
        try
        {
            local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById(timeZone));
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            local = utcNow.AddHours(7);
        }
        return local.Hour * 60 + local.Minute;
    }
}
