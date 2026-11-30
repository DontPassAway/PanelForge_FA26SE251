using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Catalog;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Readership;

/// <summary>Body của POST /api/catalog/chapters/{id}/read-heartbeat.</summary>
/// <param name="SessionId">Mã phiên do client sinh mỗi lần mở chương (UUID).</param>
/// <param name="PageIndex">Trang đang xem, đếm từ 0.</param>
/// <param name="DwellSeconds">Thời gian đọc lũy kế của phiên (giây), không phải phần tăng thêm.</param>
/// <param name="Completed">Đã tới trang cuối.</param>
/// <param name="Platform">web | mobile.</param>
/// <param name="LanguageCode">Ấn bản ngôn ngữ đang đọc (vi/en); trống = ngôn ngữ gốc.</param>
public sealed record ReadHeartbeatRequest(
    string? SessionId,
    int PageIndex,
    int DwellSeconds,
    bool Completed,
    string? Platform,
    string? LanguageCode);

/// <summary>
/// RDR-02: nhận beacon đọc và đưa vào bộ đệm, không chạm DB trên đường request. Kiểm tra chương đã phát hành,
/// đúng ấn bản ngôn ngữ được làm khi flush (beacon không hợp lệ bị bỏ ở đó).
/// </summary>
public sealed record RecordReadHeartbeatCommand(Guid ChapterId, ReadHeartbeatRequest Request, string? IpAddress)
    : IRequest<Result<bool>>;

public sealed class RecordReadHeartbeatCommandHandler : IRequestHandler<RecordReadHeartbeatCommand, Result<bool>>
{
    private readonly IReadHeartbeatBuffer _buffer;
    private readonly ICurrentUserService _currentUser;

    public RecordReadHeartbeatCommandHandler(IReadHeartbeatBuffer buffer, ICurrentUserService currentUser)
    {
        _buffer = buffer;
        _currentUser = currentUser;
    }

    public Task<Result<bool>> Handle(RecordReadHeartbeatCommand cmd, CancellationToken ct)
    {
        var req = cmd.Request;
        var sessionKey = req.SessionId?.Trim();
        if (string.IsNullOrEmpty(sessionKey) || sessionKey.Length > ChapterReadSession.MaxSessionKeyLength)
            return Task.FromResult(Result<bool>.Failure("sessionId không hợp lệ.", ResultErrorCodes.Validation));
        if (req.PageIndex < 0 || req.DwellSeconds < 0)
            return Task.FromResult(Result<bool>.Failure("pageIndex và dwellSeconds không được âm.", ResultErrorCodes.Validation));

        var language = ContentLanguages.Normalize(req.LanguageCode);
        if (language is null)
            return Task.FromResult(Result<bool>.Failure("Ngôn ngữ không được hỗ trợ.", ResultErrorCodes.Validation));

        var viewerKey = RecordChapterViewCommandHandler.ViewerKey(_currentUser.UserId, cmd.IpAddress);
        if (viewerKey is null) return Task.FromResult(Result<bool>.Success(false));

        var accepted = _buffer.TryEnqueue(new ReadHeartbeat(
            cmd.ChapterId, sessionKey, viewerKey, language, ReaderPlatforms.Normalize(req.Platform),
            req.PageIndex, req.DwellSeconds, req.Completed, DateTime.UtcNow));
        return Task.FromResult(Result<bool>.Success(accepted));
    }
}
