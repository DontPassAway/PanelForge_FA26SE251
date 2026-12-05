using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Commands.AddBibleEntryRevision;
using PanelForge.Application.Features.Bible.Commands.UploadBibleReferenceImage;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Commands.SubmitBibleConcept;

/// <summary>
/// Artist nộp bản vẽ Concept cho phiên bản hiện hành của mục Bible: thêm sự kiện ConceptSubmitted vào chính phiên bản
/// đó (không tăng VersionNumber). TASK-41.6 #2 (Q19): Writer định nghĩa mục, Artist chỉ vẽ, nên tên/mô tả/đặc tả/
/// giai đoạn gửi kèm bị bỏ qua, nội dung của Writer giữ nguyên. TASK-41.6 #4: nộp lại khi bản đang chờ Editor được
/// phép (thay ảnh, thêm sự kiện mới); Editor khoá theo conceptEventId cũ sẽ nhận 409. Bản đã khoá Canon → 409.
/// </summary>
public sealed record SubmitBibleConceptCommand(
    Guid SeriesId,
    Guid BibleEntryId,
    Guid ArtistUserId,
    SubmitConceptArtRequest Body
) : IRequest<Result<BibleEntryRevisionDto>>;

public sealed class SubmitBibleConceptCommandHandler : IRequestHandler<SubmitBibleConceptCommand, Result<BibleEntryRevisionDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly ISender _sender;
    private readonly IAssetStorage _storage;
    private readonly IWorkspaceAuthorizationService? _auth;

    public SubmitBibleConceptCommandHandler(IPanelForgeDbContext db, ISender sender, IAssetStorage storage, IWorkspaceAuthorizationService? auth = null)
    {
        _db = db;
        _sender = sender;
        _storage = storage;
        _auth = auth;
    }

    public async Task<Result<BibleEntryRevisionDto>> Handle(SubmitBibleConceptCommand cmd, CancellationToken ct)
    {
        if (_auth is not null && !await _auth.HasSeriesRoleAsync(cmd.ArtistUserId, cmd.SeriesId, [WorkspaceRole.Artist], ct))
            return Result<BibleEntryRevisionDto>.Failure("Chỉ Artist của Series được nộp concept.", ResultErrorCodes.Forbidden);

        var body = cmd.Body;
        if (string.IsNullOrWhiteSpace(body.EffectiveImageUrl))
            return Result<BibleEntryRevisionDto>.Failure("Thiếu ảnh bản vẽ Concept.", ResultErrorCodes.Validation);

        // Entry phải thuộc SeriesBible của seriesId trên route (chống IDOR, như AddBibleEntryRevision)
        var bibleId = await _db.SeriesBibles
            .Where(b => b.SeriesId == cmd.SeriesId)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(ct);

        var entry = bibleId is null
            ? null
            : await _db.BibleEntries
                .Include(e => e.Revisions).ThenInclude(r => r.Events)
                .FirstOrDefaultAsync(e => e.Id == cmd.BibleEntryId && e.SeriesBibleId == bibleId.Value, ct);
        if (entry is null)
            return Result<BibleEntryRevisionDto>.Failure($"Mục BibleEntry {cmd.BibleEntryId} không tồn tại.", ResultErrorCodes.NotFound);

        // V2.6 (BIB-10 / 4A): Chặn nộp concept khi mục còn là nháp hoặc mô tả rỗng
        if (entry.IsStub || string.IsNullOrWhiteSpace(entry.Description))
            return Result<BibleEntryRevisionDto>.Failure("Thực thể chưa được Writer viết định nghĩa.", ResultErrorCodes.Conflict);

        // Nhắm đúng giai đoạn: RevisionId tường minh; mặc định là giai đoạn hiện hành.
        BibleEntryRevision? target;
        if (body.RevisionId is { } revisionId)
        {
            target = entry.Revisions.FirstOrDefault(r => r.Id == revisionId);
            if (target is null)
                return Result<BibleEntryRevisionDto>.Failure($"Revision {revisionId} không tồn tại.", ResultErrorCodes.NotFound);
            var normStage = BibleNameNormalizer.Normalize(target.StageName);
            var latestOfStage = entry.Revisions
                .Where(r => string.Equals(BibleNameNormalizer.Normalize(r.StageName), normStage, StringComparison.OrdinalIgnoreCase))
                .MaxBy(r => r.VersionNumber);
            if (latestOfStage != null && latestOfStage != target)
                return Result<BibleEntryRevisionDto>.Failure(
                    $"v{target.VersionNumber} không còn là bản mới nhất của giai đoạn; hãy nộp cho bản mới nhất.", ResultErrorCodes.Conflict);
        }
        else
        {
            target = entry.GetDisplayRevision();
        }

        var targetStageNorm = target != null ? BibleNameNormalizer.Normalize(target.StageName) : "";
        var latestVersion = target != null
            ? entry.Revisions
                .Where(r => string.Equals(BibleNameNormalizer.Normalize(r.StageName), targetStageNorm, StringComparison.OrdinalIgnoreCase))
                .Select(r => r.VersionNumber)
                .DefaultIfEmpty(0)
                .Max()
            : 0;

        if (body.ExpectedVersionNumber is { } expected && expected != latestVersion)
            return Result<BibleEntryRevisionDto>.Failure(
                $"Xung đột phiên bản: bạn đang sửa từ version {expected} nhưng biến thể '{target?.StageName}' đã có version {latestVersion}. " +
                "Vui lòng tải lại nội dung mới nhất rồi gửi lại.",
                ResultErrorCodes.Conflict);

        // Chốt 2026-12-05: đã có người được giao (thời kỳ trước, rồi tới cả mục) thì chỉ người đó được nộp; chưa giao thì Artist nào cũng được.
        if (entry.AssignedArtistFor(target) is { } assignee && assignee != cmd.ArtistUserId)
            return Result<BibleEntryRevisionDto>.Failure(
                "Thiết kế này đã giao cho Artist khác; chỉ người được giao được nộp bản vẽ.", ResultErrorCodes.Forbidden);

        // Mục chưa có phiên bản nào: tạo bản đầu kèm ảnh, nội dung lấy nguyên từ định nghĩa của Writer.
        if (target is null)
            return await _sender.Send(new AddBibleEntryRevisionCommand(
                SeriesId: cmd.SeriesId,
                BibleEntryId: cmd.BibleEntryId,
                UserId: cmd.ArtistUserId,
                Summary: body.EffectiveSummary,
                Name: null,
                Description: null,
                DetailsJson: null,
                ReferenceImageUrl: body.EffectiveImageUrl,
                StageName: null,
                ExpectedVersionNumber: body.ExpectedVersionNumber,
                ArtistUserId: cmd.ArtistUserId,
                TargetRevisionId: null), ct);

        if (target.IsLocked)
            return Result<BibleEntryRevisionDto>.Failure(
                $"Phiên bản v{target.VersionNumber} đã khoá Canon. Muốn đổi thiết kế, Writer phải tạo bản Thay thế (supersede).",
                ResultErrorCodes.Conflict);

        // Q20: SHA của ảnh do server lấy từ kho Bible, bỏ qua body.AssetSha256 client gửi
        var (found, sha) = await UploadBibleReferenceImageCommandHandler.ResolveShaAsync(
            _storage, cmd.SeriesId, body.EffectiveImageUrl, ct);
        if (!found)
            return Result<BibleEntryRevisionDto>.Failure(
                UploadBibleReferenceImageCommandHandler.ConceptImageNotFound, ResultErrorCodes.Validation);

        target.SubmitConcept(cmd.ArtistUserId, body.EffectiveImageUrl, body.EffectiveSummary, sha);
        entry.UpdatedBy = cmd.ArtistUserId.ToString();
        await BibleNotifications.NotifyConceptSubmittedAsync(_db, cmd.SeriesId, entry, cmd.ArtistUserId, ct);
        await _db.SaveChangesAsync(ct);

        return Result<BibleEntryRevisionDto>.Success(BibleEntryRevisionDto.From(target));
    }
}
