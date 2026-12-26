using MediatR;
using PanelForge.Application.Features.AiImages.Common;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.Bible.Commands.AddBibleEntryRevision;
using PanelForge.Application.Features.Bible.Commands.UploadBibleReferenceImage;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.UseBibleAiImageDraft;

/// <summary>
/// Artist "Dùng" một Model Sheet AI = nộp ảnh làm bản vẽ Concept cho đúng biến thể đã chọn (như Artist nộp
/// concept, sự kiện ConceptSubmitted ghi rõ nguồn AI). Ảnh được chép vào kho Bible theo SHA-256 (BR-04, file không ghi đè). Canon chỉ
/// khoá khi một Editor KHÁC xác nhận (BR-06, luật sẵn có của ConfirmBibleEntryRevision). Bản đã khoá Canon → 409: Writer tạo bản Thay thế.
/// Mục chưa có bản nào → tạo bản đầu kèm ảnh (nội dung lấy từ định nghĩa của Writer).
/// </summary>
public sealed record UseBibleAiImageDraftCommand(
    Guid SeriesId, Guid DraftId, Guid UserId, int? ExpectedVersionNumber = null, string? Note = null, Guid? TargetRevisionId = null)
    : IRequest<Result<BibleEntryRevisionDto>>;

public sealed class UseBibleAiImageDraftCommandHandler : IRequestHandler<UseBibleAiImageDraftCommand, Result<BibleEntryRevisionDto>>
{
    public const int MaxNoteLength = 500;

    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;
    private readonly IAssetStorage _storage;
    private readonly ISender _sender;

    public UseBibleAiImageDraftCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth, IAssetStorage storage, ISender sender)
    {
        _db = db;
        _auth = auth;
        _storage = storage;
        _sender = sender;
    }

    private static Result<BibleEntryRevisionDto> Fail(string message, string code) => AiRunHelpers.Fail<BibleEntryRevisionDto>(message, code);

    public async Task<Result<BibleEntryRevisionDto>> Handle(UseBibleAiImageDraftCommand cmd, CancellationToken ct)
    {
        if (cmd.Note is { Length: > MaxNoteLength }) return Fail($"Ghi chú tối đa {MaxNoteLength} ký tự.", ResultErrorCodes.Validation);
        var draft = await _db.AiImageDrafts.FirstOrDefaultAsync(d => d.Id == cmd.DraftId && d.SeriesId == cmd.SeriesId, ct);
        if (draft is null) return Fail("Nháp ảnh AI không tồn tại trong Series này.", ResultErrorCodes.NotFound);
        if (draft.BibleEntryId is not { } entryId) return Fail("Nháp này là ảnh panel, không áp vào Bible.", ResultErrorCodes.Validation);
        if (draft.Status != AiImageDraftStatus.Ready)
            return Fail($"Nháp đang ở trạng thái {draft.Status}, không dùng được.", ResultErrorCodes.Conflict);
        if (!await BibleConceptAccess.IsArtistAsync(_auth, cmd.UserId, draft.SeriesId, ct))
            return Fail("Chỉ Artist được nộp Model Sheet.", ResultErrorCodes.Forbidden);
        var level = await _db.Series.AsNoTracking().Where(s => s.Id == draft.SeriesId).Select(s => s.AiImageLevel).FirstOrDefaultAsync(ct);
        if (level == AiImageLevel.Off) return Fail("AI sinh ảnh đang tắt cho Series này.", ResultErrorCodes.AiDisabled);

        var bibleId = await _db.SeriesBibles.AsNoTracking().Where(b => b.SeriesId == draft.SeriesId)
            .Select(b => (Guid?)b.Id).FirstOrDefaultAsync(ct);
        var entry = bibleId is null ? null : await _db.BibleEntries.Include(e => e.Revisions).ThenInclude(r => r.Events)
            .FirstOrDefaultAsync(e => e.Id == entryId && e.SeriesBibleId == bibleId.Value, ct);
        if (entry is null) return Fail("Mục Bible của nháp không còn tồn tại.", ResultErrorCodes.NotFound);
        var targetId = AiImageDraftRules.BibleTarget(draft);
        if (cmd.TargetRevisionId.HasValue && cmd.TargetRevisionId != targetId)
            return Fail("Biến thể không khớp với nháp.", ResultErrorCodes.Conflict);
        var target = entry.Revisions.FirstOrDefault(r => r.Id == targetId);
        if (targetId.HasValue && target == null) return Fail("Không tìm thấy biến thể.", ResultErrorCodes.NotFound);
        if (!targetId.HasValue && entry.GetDisplayRevision() != null)
            return Fail("Mục đã có phiên bản mới. Hãy sinh lại.", ResultErrorCodes.Conflict);
        if (!BibleConceptAccess.CanSubmit(entry, target, cmd.UserId))
            return Fail("Thiết kế đã giao cho Artist khác.", ResultErrorCodes.Forbidden);
        if (target is { IsLocked: true })
            return Fail($"Bản v{target.VersionNumber} đã khoá Canon nên không sửa được. Muốn đổi, Writer tạo thời kỳ mới.", ResultErrorCodes.CanonLocked);
        if ((target != null && !entry.LatestRevisionPerStage().Contains(target))
            || (cmd.ExpectedVersionNumber is { } expected && expected != (target?.VersionNumber ?? 0)))
            return Fail("Mục Bible vừa có bản mới. Tải lại rồi chọn lại.", ResultErrorCodes.StaleData);

        // Chép ảnh vào kho Bible theo SHA (cùng URL với ảnh tải tay nên Q20 lấy lại được SHA từ URL)
        var asset = await _db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == draft.AssetId && a.WorkspaceId == draft.WorkspaceId, ct);
        var bytes = asset is null ? null : await ReadAsync(asset, ct);
        if (asset is null || bytes is null || asset.Sha256 != draft.Sha256) return Fail("Ảnh của nháp không còn trong kho.", ResultErrorCodes.Conflict);
        var key = UploadBibleReferenceImageCommandHandler.StorageKey(draft.SeriesId, asset.Sha256);
        if (await StorageQuota.ReserveAsync(_db, _storage, draft.WorkspaceId, key, bytes.Length, ct) is { } reserveError)
            return Fail(reserveError, ResultErrorCodes.Conflict);
        await _storage.SaveAsync(key, bytes, new AssetObjectInfo(asset.ContentType, new Dictionary<string, string>
        {
            ["kind"] = "bible-reference", ["source"] = $"ai-model-sheet {draft.Provider}/{draft.Model}", ["draft"] = draft.Id.ToString("N")
        }), ct);
        var url = $"/api/series/{draft.SeriesId}/bible/assets/{asset.Sha256}";
        var note = $"Model Sheet AI ({draft.Provider}/{draft.Model}, nháp {draft.Id:N})"
                   + (string.IsNullOrWhiteSpace(cmd.Note) ? "" : $": {cmd.Note.Trim()}");

        if (target is null)
        {
            await _db.SaveChangesAsync(ct); // giữ phần quota đã giữ cho file vừa lưu
            var created = await _sender.Send(new AddBibleEntryRevisionCommand(
                SeriesId: draft.SeriesId, BibleEntryId: entry.Id, UserId: cmd.UserId, Summary: note, Name: null, Description: null,
                DetailsJson: null, ReferenceImageUrl: url, StageName: null, ExpectedVersionNumber: cmd.ExpectedVersionNumber,
                ArtistUserId: cmd.UserId, TargetRevisionId: null), ct);
            if (!created.IsSuccess) return created;
            draft.MarkUsedForBible(created.Value!.Id, cmd.UserId);
            await _db.SaveChangesAsync(ct);
            return created;
        }

        target.SubmitConcept(cmd.UserId, url, note, asset.Sha256);
        entry.UpdatedBy = cmd.UserId.ToString();
        draft.MarkUsedForBible(target.Id, cmd.UserId);
        await BibleNotifications.NotifyConceptSubmittedAsync(_db, draft.SeriesId, entry, cmd.UserId, ct);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            return Fail("Có người vừa đổi mục Bible hoặc nháp này. Tải lại rồi thử lại.", ResultErrorCodes.StaleData);
        }
        return Result<BibleEntryRevisionDto>.Success(BibleEntryRevisionDto.From(target));
    }

    private async Task<byte[]?> ReadAsync(Asset asset, CancellationToken ct)
    {
        await using var stream = await _storage.OpenReadAsync(asset.StorageKey, ct);
        if (stream is null) return null;
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct);
        return ms.ToArray();
    }
}
