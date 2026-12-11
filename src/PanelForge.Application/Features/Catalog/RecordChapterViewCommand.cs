using System.Security.Cryptography;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Catalog;

/// <summary>
/// Reader mở xong nội dung một chương → ghi một lượt đọc. Chỉ tính chương đã phát hành mà người xem có quyền đọc
/// (không tính lượt bị paywall chặn); cùng người xem đọc lại trong <see cref="ChapterView.DedupWindow"/> không tính thêm.
/// Trả <c>true</c> nếu lượt được ghi.
/// </summary>
public sealed record RecordChapterViewCommand(Guid ChapterId, string? IpAddress, string? Language = null) : IRequest<Result<bool>>;

public sealed class RecordChapterViewCommandHandler : IRequestHandler<RecordChapterViewCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly ICurrentUserService _currentUser;

    public RecordChapterViewCommandHandler(IPanelForgeDbContext db, ICurrentUserService currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<bool>> Handle(RecordChapterViewCommand cmd, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var chapter = await _db.Chapters.AsNoTracking()
            .Where(c => c.Id == cmd.ChapterId && c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now)
            .Select(c => new { c.Id, c.SeriesId, c.Series.WorkspaceId })
            .FirstOrDefaultAsync(ct);
        if (chapter is null)
            return Result<bool>.Failure("Không tìm thấy chương đã phát hành.", ResultErrorCodes.NotFound);

        var language = ContentLanguages.Normalize(cmd.Language);
        if (language is null)
            return Result<bool>.Failure("Ngôn ngữ không được hỗ trợ.", ResultErrorCodes.Validation);

        var available = await ChapterReadAccess.AvailableLanguagesAsync(_db, chapter.Id, ct, now);
        if (!available.Contains(language))
            return Result<bool>.Failure(ChapterReadAccess.LanguageUnavailableMessage, ResultErrorCodes.EditionNotPublished);

        // Chương trả phí chưa mua vẫn đọc được trang xem trước → mở chương cũng tính một lượt xem.
        var userId = _currentUser.UserId;

        var viewerKey = ViewerKey(userId, cmd.IpAddress);
        if (viewerKey is null) return Result<bool>.Success(false);

        // Kiểm tra trùng + ghi phải nguyên tử: hai request song song (double-tap, React StrictMode, tab trùng) của cùng
        // người xem/chương trước đây cùng qua AnyAsync và ghi 2 lượt. Khoá theo (chương, người xem) trong tiến trình;
        // ponytail: chạy nhiều instance API thì cần advisory lock Postgres — hiện triển khai một instance.
        var gate = Gate(chapter.Id, viewerKey);
        await gate.WaitAsync(ct);
        try
        {
            var since = now - ChapterView.DedupWindow;
            var recent = await _db.ChapterViews.AnyAsync(
                v => v.ChapterId == chapter.Id && v.ViewerKey == viewerKey && v.ViewedAt >= since, ct);
            if (recent) return Result<bool>.Success(false);

            _db.ChapterViews.Add(ChapterView.Create(chapter.Id, chapter.SeriesId, viewerKey, now, language));
            await _db.SaveChangesAsync(ct);
            return Result<bool>.Success(true);
        }
        finally
        {
            gate.Release();
        }
    }

    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private static SemaphoreSlim Gate(Guid chapterId, string viewerKey) =>
        Gates[(int)((uint)HashCode.Combine(chapterId, viewerKey) % (uint)Gates.Length)];

    /// <summary>"u:{userId}" hoặc "a:{sha256(ip)}" — không lưu IP thô.</summary>
    internal static string? ViewerKey(Guid? userId, string? ip)
    {
        if (userId is { } id) return $"u:{id:N}";
        if (string.IsNullOrWhiteSpace(ip)) return null;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(ip.Trim()));
        return $"a:{Convert.ToHexString(hash)[..40]}";
    }
}
