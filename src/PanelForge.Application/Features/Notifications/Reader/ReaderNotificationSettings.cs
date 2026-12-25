using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Notifications.Reader;

// ─── Tùy chọn thông báo (M18) ────────────────────────────────────────────────

/// <summary>Giờ yên lặng "HH:mm"–"HH:mm" theo <see cref="NotificationPreferencesDto.TimeZone"/>.</summary>
public sealed record QuietHoursDto(string Start, string End);

/// <summary>GET/PUT /api/users/me/notification-preferences (TASK-43). QuietHours null = tắt giờ yên lặng.</summary>
public sealed record NotificationPreferencesDto(
    bool NewEpisodes,
    bool WalletTransactions,
    bool System,
    QuietHoursDto? QuietHours,
    IReadOnlyList<Guid> MutedSeriesIds,
    string TimeZone = ReaderNotificationPreference.DefaultTimeZone);

public sealed record GetMyNotificationPreferencesQuery(Guid UserId) : IRequest<Result<NotificationPreferencesDto>>;

public sealed record UpdateMyNotificationPreferencesCommand(Guid UserId, NotificationPreferencesDto Preferences)
    : IRequest<Result<NotificationPreferencesDto>>;

public sealed class ReaderNotificationPreferencesHandlers :
    IRequestHandler<GetMyNotificationPreferencesQuery, Result<NotificationPreferencesDto>>,
    IRequestHandler<UpdateMyNotificationPreferencesCommand, Result<NotificationPreferencesDto>>
{
    private readonly IPanelForgeDbContext _db;

    public ReaderNotificationPreferencesHandlers(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<NotificationPreferencesDto>> Handle(GetMyNotificationPreferencesQuery q, CancellationToken ct)
    {
        var pref = await _db.ReaderNotificationPreferences.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == q.UserId, ct);
        return Result<NotificationPreferencesDto>.Success(ToDto(pref ?? ReaderNotificationPreference.Create(q.UserId)));
    }

    public async Task<Result<NotificationPreferencesDto>> Handle(UpdateMyNotificationPreferencesCommand c, CancellationToken ct)
    {
        var dto = c.Preferences;
        int? start = null, end = null;
        if (dto.QuietHours is { } quiet)
        {
            start = ParseMinute(quiet.Start);
            end = ParseMinute(quiet.End);
            if (start is null || end is null)
                return Result<NotificationPreferencesDto>.Failure("Giờ yên lặng phải có dạng HH:mm.", ResultErrorCodes.Validation);
        }
        var zone = string.IsNullOrWhiteSpace(dto.TimeZone) ? ReaderNotificationPreference.DefaultTimeZone : dto.TimeZone.Trim();
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
            return Result<NotificationPreferencesDto>.Failure($"Múi giờ '{zone}' không hợp lệ.", ResultErrorCodes.Validation);

        var pref = await _db.ReaderNotificationPreferences.FirstOrDefaultAsync(p => p.UserId == c.UserId, ct);
        if (pref is null)
        {
            pref = ReaderNotificationPreference.Create(c.UserId);
            _db.ReaderNotificationPreferences.Add(pref);
        }
        try
        {
            pref.Update(dto.NewEpisodes, dto.WalletTransactions, dto.System, start, end, zone, dto.MutedSeriesIds);
        }
        catch (ArgumentException ex)
        {
            return Result<NotificationPreferencesDto>.Failure(ex.Message, ResultErrorCodes.Validation);
        }
        await _db.SaveChangesAsync(ct);
        return Result<NotificationPreferencesDto>.Success(ToDto(pref));
    }

    private static int? ParseMinute(string? hhmm)
    {
        var parts = (hhmm ?? "").Trim().Split(':');
        return parts.Length == 2 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m)
               && h is >= 0 and < 24 && m is >= 0 and < 60
            ? h * 60 + m
            : null;
    }

    private static string Format(int minute) => $"{minute / 60:00}:{minute % 60:00}";

    private static NotificationPreferencesDto ToDto(ReaderNotificationPreference p) => new(
        p.NewEpisodes,
        p.WalletTransactions,
        p.System,
        p.QuietStartMinute is { } s && p.QuietEndMinute is { } e ? new QuietHoursDto(Format(s), Format(e)) : null,
        p.MutedSeriesIds.ToList(),
        p.TimeZone);
}

// ─── Thiết bị nhận push ──────────────────────────────────────────────────────

/// <summary>POST /api/users/me/push-devices — app gửi token FCM sau đăng nhập và mỗi khi token đổi.</summary>
public sealed record RegisterPushDeviceCommand(Guid UserId, string Token, string Platform) : IRequest<Result<bool>>;

/// <summary>POST /api/users/me/push-devices/unregister — gỡ token khi đăng xuất / tắt push trên máy.</summary>
public sealed record UnregisterPushDeviceCommand(Guid UserId, string Token) : IRequest<Result<bool>>;

public sealed class PushDeviceHandlers :
    IRequestHandler<RegisterPushDeviceCommand, Result<bool>>,
    IRequestHandler<UnregisterPushDeviceCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _db;

    public PushDeviceHandlers(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<bool>> Handle(RegisterPushDeviceCommand c, CancellationToken ct)
    {
        var token = c.Token?.Trim() ?? "";
        var existing = await _db.PushDevices.FirstOrDefaultAsync(d => d.Token == token, ct);
        try
        {
            if (existing is null)
            {
                // Giữ tối đa MaxDevicesPerUser máy mới nhất của mỗi người.
                var mine = await _db.PushDevices.Where(d => d.UserId == c.UserId).OrderByDescending(d => d.LastSeenAt).ToListAsync(ct);
                _db.PushDevices.RemoveRange(mine.Skip(PushDevice.MaxDevicesPerUser - 1));
                _db.PushDevices.Add(PushDevice.Create(c.UserId, token, c.Platform));
            }
            else
            {
                existing.Assign(c.UserId, token, c.Platform);
            }
        }
        catch (ArgumentException ex)
        {
            return Result<bool>.Failure(ex.Message, ResultErrorCodes.Validation);
        }
        await _db.SaveChangesAsync(ct);
        return Result<bool>.Success(true);
    }

    public async Task<Result<bool>> Handle(UnregisterPushDeviceCommand c, CancellationToken ct)
    {
        var token = c.Token?.Trim() ?? "";
        // Chỉ gỡ token của chính người gọi.
        var device = await _db.PushDevices.FirstOrDefaultAsync(d => d.Token == token && d.UserId == c.UserId, ct);
        if (device is not null)
        {
            _db.PushDevices.Remove(device);
            await _db.SaveChangesAsync(ct);
        }
        return Result<bool>.Success(true);
    }
}

// ─── Thông báo hệ thống ──────────────────────────────────────────────────────

/// <summary>POST /api/admin/announcements — Admin gửi thông báo hệ thống tới mọi tài khoản đang hoạt động. Trả số người nhận.</summary>
public sealed record SendSystemAnnouncementCommand(Guid AdminUserId, string Title, string Message) : IRequest<Result<int>>;

public sealed class SendSystemAnnouncementCommandHandler : IRequestHandler<SendSystemAnnouncementCommand, Result<int>>
{
    private const int BatchSize = 1000;
    private readonly IPanelForgeDbContext _db;

    public SendSystemAnnouncementCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<int>> Handle(SendSystemAnnouncementCommand c, CancellationToken ct)
    {
        var title = c.Title?.Trim() ?? "";
        var message = c.Message?.Trim() ?? "";
        if (title.Length is 0 or > 200 || message.Length is 0 or > 2000)
            return Result<int>.Failure("Tiêu đề (tối đa 200 ký tự) và nội dung (tối đa 2000 ký tự) là bắt buộc.", ResultErrorCodes.Validation);

        var ids = await _db.Users.AsNoTracking().Where(u => u.IsActive).Select(u => u.Id).ToListAsync(ct);
        foreach (var batch in ids.Chunk(BatchSize))
        {
            foreach (var id in batch) _db.Notifications.Add(Notification.Create(id, NotificationType.SystemAnnouncement, title, message));
            await _db.SaveChangesAsync(ct);
        }
        var total = ids.Count;

        _db.AuditLogs.Add(PanelForge.Domain.Entities.Audit.AuditLog.Create(
            action: "SYSTEM_ANNOUNCEMENT",
            entityName: "Notification",
            entityId: NotificationType.SystemAnnouncement.ToString(),
            userId: c.AdminUserId,
            details: $"Gửi thông báo hệ thống \"{title}\" tới {total} tài khoản."));
        await _db.SaveChangesAsync(ct);
        return Result<int>.Success(total);
    }
}
