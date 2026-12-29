using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Services;

namespace PanelForge.Application.Features.Pages.Queries.SplitArtwork;

/// <summary>
/// Gợi ý tách panel + bong bóng từ ảnh vẽ cả trang. Chỉ trả toạ độ, không lưu gì.
/// Thứ tự đọc của gợi ý tính theo hướng của Series bằng <see cref="PanelReadingOrder"/>, không theo hướng client gửi.
/// Quyền Workspace/Series (Producer, Artist) kiểm ở controller qua RequireWorkspaceRole theo pageId.
/// </summary>
public sealed record SplitArtworkQuery(
    Guid PageId,
    Stream ImageStream,
    string FileName,
    long? SizeBytes = null)
    : IRequest<Result<PanelSplitResult>>;

public sealed class SplitArtworkQueryHandler : IRequestHandler<SplitArtworkQuery, Result<PanelSplitResult>>
{
    private const int MagicHeaderBytes = 12;
    private readonly IPanelForgeDbContext _db;
    private readonly IPanelSplitter _splitter;

    public SplitArtworkQueryHandler(IPanelForgeDbContext db, IPanelSplitter splitter)
    {
        _db = db;
        _splitter = splitter;
    }

    public async Task<Result<PanelSplitResult>> Handle(SplitArtworkQuery query, CancellationToken ct)
    {
        // Bảng quan hệ đủ để biết Page tồn tại; không dựng lại event stream Marten chỉ để kiểm
        var direction = await (
                from p in _db.Pages.AsNoTracking()
                join c in _db.Chapters on p.ChapterId equals c.Id
                join s in _db.Series on c.SeriesId equals s.Id
                where p.Id == query.PageId
                select (ReadingDirection?)s.ReadingDirection)
            .FirstOrDefaultAsync(ct);
        if (direction is null)
            return Result<PanelSplitResult>.Failure("Trang này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        // Cùng giới hạn với artwork: đây là ảnh trang Artist sắp tải lên
        var size = query.SizeBytes ?? (query.ImageStream.CanSeek ? query.ImageStream.Length : 0);
        if (await UploadLimits.CheckAsync(_db, UploadKind.Artwork, size, ct) is { } tooLarge)
            return Result<PanelSplitResult>.Failure(tooLarge, ResultErrorCodes.FileTooLarge);

        var (validMagic, splitterStream, ownedStream) = await ValidateImageMagicBytesAsync(query.ImageStream, ct);
        await using var _ = ownedStream;
        if (!validMagic)
            return Result<PanelSplitResult>.Failure(
                "File không phải ảnh PNG, JPEG hoặc WebP hợp lệ.", ResultErrorCodes.Validation);

        try
        {
            var split = await _splitter.SplitAsync(splitterStream, query.FileName, ct);
            return Result<PanelSplitResult>.Success(OrderForReading(split, direction.Value));
        }
        catch (InvalidImageException ex)
        {
            // Chỉ lỗi đầu vào; lỗi native thật nổi lên middleware (500) và được log
            return Result<PanelSplitResult>.Failure(ex.Message, ResultErrorCodes.Validation);
        }
    }

    private static PanelSplitResult OrderForReading(PanelSplitResult split, ReadingDirection direction)
    {
        var orders = PanelReadingOrder.Compute(
            split.Panels.Select(p => new PanelReadingOrder.Box(p.Bbox[0], p.Bbox[1], p.Bbox[2], p.Bbox[3])).ToList(),
            direction);
        var byOldOrder = split.Panels.Select((p, i) => (p.Order, New: orders[i])).ToDictionary(x => x.Order, x => x.New);
        var panels = split.Panels.Select((p, i) => p with { Order = orders[i] }).OrderBy(p => p.Order).ToList();
        var bubbles = split.Bubbles
            .Select(b => b with { PanelOrder = byOldOrder.GetValueOrDefault(b.PanelOrder, b.PanelOrder) })
            .OrderBy(b => b.PanelOrder).ThenBy(b => b.Bbox[1])
            .ToList();
        return split with { Panels = panels, Bubbles = bubbles };
    }

    private static async Task<(bool IsValid, Stream Stream, MemoryStream? OwnedStream)> ValidateImageMagicBytesAsync(
        Stream source, CancellationToken ct)
    {
        var header = new byte[MagicHeaderBytes];
        var read = 0;

        if (source.CanSeek)
        {
            var origin = source.Position;
            while (read < header.Length)
            {
                var n = await source.ReadAsync(header.AsMemory(read, header.Length - read), ct);
                if (n == 0) break;
                read += n;
            }
            source.Position = origin;

            var magicOk = AssetRules.DetectImageContentType(read == header.Length ? header : header[..read]) is not null;
            return (magicOk, source, null);
        }

        while (read < header.Length)
        {
            var n = await source.ReadAsync(header.AsMemory(read, header.Length - read), ct);
            if (n == 0) break;
            read += n;
        }

        var prefix = header[..read];
        if (AssetRules.DetectImageContentType(prefix) is null)
            return (false, source, null);

        var buffered = new MemoryStream();
        await buffered.WriteAsync(prefix, ct);
        await source.CopyToAsync(buffered, ct);
        buffered.Position = 0;
        return (true, buffered, buffered);
    }
}
