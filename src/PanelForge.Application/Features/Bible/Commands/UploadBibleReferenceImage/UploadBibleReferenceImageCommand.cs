using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Quotas.Common;

namespace PanelForge.Application.Features.Bible.Commands.UploadBibleReferenceImage;

/// <summary>
/// FR-Producer-02, hướng B: Producer, Writer hoặc Artist tải ảnh reference sheet lên kho (ảnh chỉ thành canon khi Editor khoá canon revision chứa nó). URL trả về được gửi vào <c>ReferenceImageUrl</c>
/// khi tạo mục hoặc thêm revision, nên ảnh gắn theo từng version (BR-01, BR-15). Khoá theo SHA-256 nội dung:
/// cùng ảnh thì cùng URL, file đã lưu không bao giờ bị ghi đè.
/// </summary>
public sealed record UploadBibleReferenceImageCommand(Guid SeriesId, byte[] Content) : IRequest<Result<BibleReferenceImageDto>>;

public sealed record BibleReferenceImageDto(string Url, string Sha256, string ContentType, long SizeBytes);

public sealed class UploadBibleReferenceImageCommandHandler : IRequestHandler<UploadBibleReferenceImageCommand, Result<BibleReferenceImageDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IAssetStorage _storage;

    public UploadBibleReferenceImageCommandHandler(IPanelForgeDbContext db, IAssetStorage storage)
    {
        _db = db;
        _storage = storage;
    }

    public static string StorageKey(Guid seriesId, string sha256) => $"bible/{seriesId:N}/{sha256}";

    /// <summary>
    /// Q20 / BR-04: SHA-256 của ảnh concept do server lấy, không tin giá trị client gửi. Ảnh tải lên kho Bible của series có URL
    /// khoá theo SHA server tính lúc tải lên (file không bị ghi đè) → lấy SHA từ URL và kiểm file còn trong kho.
    /// URL ngoài kho của series → (true, null): không có SHA. URL đúng dạng kho nhưng không có file → (false, null).
    /// </summary>
    public static async Task<(bool Found, string? Sha256)> ResolveShaAsync(
        IAssetStorage storage, Guid seriesId, string imageUrl, CancellationToken ct)
    {
        var (inStore, sha) = ParseStoreUrl(seriesId, imageUrl);
        if (!inStore) return (true, null);
        if (sha is null) return (false, null);
        await using var file = await storage.OpenReadAsync(StorageKey(seriesId, sha), ct);
        return file is null ? (false, null) : (true, sha);
    }

    /// <summary>
    /// URL có thuộc kho Bible của series không (<c>/api/series/{seriesId}/bible/assets/{sha}</c>) và SHA trong đó.
    /// (false, null) = URL khác; (true, null) = đúng dạng kho nhưng SHA hỏng; (true, sha) = hợp lệ.
    /// </summary>
    public static (bool InStore, string? Sha256) ParseStoreUrl(Guid seriesId, string imageUrl)
    {
        var path = imageUrl.Trim().Split('?', '#')[0];
        var prefix = $"/api/series/{seriesId}/bible/assets/";
        var at = path.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return (false, null);

        var sha = path[(at + prefix.Length)..].ToLowerInvariant();
        return sha.Length == 64 && sha.All(Uri.IsHexDigit) ? (true, sha) : (true, null);
    }

    public const string ConceptImageNotFound = "Ảnh concept không có trong kho Bible của series, hãy tải ảnh lên lại.";

    public async Task<Result<BibleReferenceImageDto>> Handle(UploadBibleReferenceImageCommand cmd, CancellationToken ct)
    {
        if (cmd.Content.Length == 0)
            return Result<BibleReferenceImageDto>.Failure("File ảnh rỗng.", ResultErrorCodes.Validation);
        var contentType = AssetRules.DetectImageContentType(cmd.Content);
        if (contentType is null)
            return Result<BibleReferenceImageDto>.Failure("Chỉ nhận ảnh PNG, JPEG hoặc WebP.", ResultErrorCodes.Validation);
        if (AssetRules.ExceedsPixelLimit(cmd.Content))
            return Result<BibleReferenceImageDto>.Failure(AssetRules.ImageTooLargeMessage, ResultErrorCodes.Validation);
        if (await UploadLimits.CheckAsync(_db, UploadKind.ReferenceImage, cmd.Content.Length, ct) is { } tooLarge)
            return Result<BibleReferenceImageDto>.Failure(tooLarge, ResultErrorCodes.FileTooLarge);

        var workspaceId = await _db.Series.AsNoTracking()
            .Where(s => s.Id == cmd.SeriesId).Select(s => (Guid?)s.WorkspaceId).FirstOrDefaultAsync(ct);
        if (workspaceId is null)
            return Result<BibleReferenceImageDto>.Failure("Series này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var sha = AssetRules.ComputeSha256(cmd.Content);
        if (await StorageQuota.ReserveAsync(_db, _storage, workspaceId.Value, StorageKey(cmd.SeriesId, sha), cmd.Content.Length, ct) is { } reserveError)
            return Result<BibleReferenceImageDto>.Failure(reserveError, ResultErrorCodes.Conflict);
        await _storage.SaveAsync(StorageKey(cmd.SeriesId, sha), cmd.Content,
            new AssetObjectInfo(contentType, new Dictionary<string, string> { ["kind"] = "bible-reference" }), ct);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Result<BibleReferenceImageDto>.Failure(StorageQuota.ConcurrentMessage, ResultErrorCodes.StaleData);
        }

        return Result<BibleReferenceImageDto>.Success(new BibleReferenceImageDto(
            $"/api/series/{cmd.SeriesId}/bible/assets/{sha}", sha, contentType, cmd.Content.Length));
    }
}
