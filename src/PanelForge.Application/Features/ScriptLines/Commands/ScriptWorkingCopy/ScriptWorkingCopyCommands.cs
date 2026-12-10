using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.ScriptLines.Common;
using PanelForge.Application.Features.ScriptLines.Models;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Application.Features.ScriptLines.Commands.ScriptWorkingCopy;

/// <param name="BaseVersionId">Phiên bản kịch bản mới nhất mà trình soạn thảo đang sửa tiếp (null khi chương chưa có phiên bản).</param>
/// <param name="Pages">Cây Trang → Panel → dòng như body của PUT script.</param>
public sealed record ScriptWorkingCopyBody(Guid? BaseVersionId, IReadOnlyList<ScriptTreePage>? Pages);

public sealed record ScriptWorkingCopySummaryDto(Guid? BaseVersionId, int LineCount, string ContentHash, DateTime UpdatedAt);

/// <param name="IsBaseOutdated">Đã có phiên bản mới hơn <see cref="BaseVersionId"/> (người khác lưu/khôi phục): nháp đã cũ.</param>
public sealed record ScriptWorkingCopyDraftDto(
    Guid? BaseVersionId, bool IsBaseOutdated, Guid WriterUserId, int LineCount, DateTime UpdatedAt,
    IReadOnlyList<ScriptTreePage> Pages);

/// <summary>D9c: tự động lưu — ghi đè bản nháp của chương, KHÔNG tạo ScriptVersion (Lưu mới tạo).</summary>
public sealed record SaveScriptWorkingCopyCommand(Guid ChapterId, Guid UserId, ScriptWorkingCopyBody Body)
    : IRequest<Result<ScriptWorkingCopySummaryDto>>;

/// <summary>D9c: Writer bỏ bản nháp tự lưu của mình.</summary>
public sealed record DiscardScriptWorkingCopyCommand(Guid ChapterId, Guid UserId) : IRequest<Result<bool>>;

/// <summary>D9c: bản nháp tự lưu của chương (null = không có), để trình soạn thảo đề nghị khôi phục.</summary>
public sealed record GetScriptWorkingCopyDraftQuery(Guid ChapterId, Guid UserId) : IRequest<Result<ScriptWorkingCopyDraftDto?>>;

public sealed class ScriptWorkingCopyHandlers :
    IRequestHandler<SaveScriptWorkingCopyCommand, Result<ScriptWorkingCopySummaryDto>>,
    IRequestHandler<DiscardScriptWorkingCopyCommand, Result<bool>>,
    IRequestHandler<GetScriptWorkingCopyDraftQuery, Result<ScriptWorkingCopyDraftDto?>>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public ScriptWorkingCopyHandlers(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<ScriptWorkingCopySummaryDto>> Handle(SaveScriptWorkingCopyCommand cmd, CancellationToken ct)
    {
        static Result<ScriptWorkingCopySummaryDto> Fail(string msg, string code) => Result<ScriptWorkingCopySummaryDto>.Failure(msg, code);

        // Cùng quyền với sửa kịch bản: chỉ Writer (được giao), chương còn sửa được, kịch bản chưa Frozen
        var authorized = await ScriptLineRules.AuthorizeAsync(_db, _auth, cmd.UserId, cmd.ChapterId, null, ct);
        if (!authorized.IsSuccess) return Fail(authorized.ErrorMessage!, authorized.ErrorCode!);

        var latestId = await LatestVersionIdAsync(cmd.ChapterId, ct);
        // Nháp dựng trên bản cũ mà vẫn ghi thì lần Lưu sau sẽ đè mất phiên bản người khác vừa lưu/khôi phục
        if (cmd.Body.BaseVersionId != latestId)
            return Fail("Kịch bản vừa được lưu ở phiên bản khác. Tải lại rồi tiếp tục.", ResultErrorCodes.Conflict);

        var pages = cmd.Body.Pages ?? [];
        var json = JsonSerializer.Serialize(pages, Json);
        if (json.Length > ChapterScriptWorkingCopy.MaxContentLength)
            return Fail($"Bản nháp vượt {ChapterScriptWorkingCopy.MaxContentLength / (1024 * 1024)} MB.", ResultErrorCodes.Validation);
        var lineCount = pages.SelectMany(p => p.Panels ?? []).Sum(p => p.Lines?.Count ?? 0);
        var hash = AiContentValidator.Sha256(json);

        var copy = await _db.ChapterScriptWorkingCopies.FirstOrDefaultAsync(w => w.ChapterId == cmd.ChapterId, ct);
        if (copy is null)
        {
            copy = ChapterScriptWorkingCopy.Create(cmd.ChapterId, cmd.UserId, latestId, json, hash, lineCount);
            _db.ChapterScriptWorkingCopies.Add(copy);
        }
        else
        {
            // Không đè bản nháp còn hiệu lực của Writer khác (mất việc chưa lưu của họ); nháp đã cũ thì được thay
            if (copy.WriterUserId != cmd.UserId && copy.BaseVersionId == latestId)
                return Fail("Writer khác đang có bản nháp tự lưu chưa lưu của chương này.", ResultErrorCodes.Conflict);
            copy.Update(cmd.UserId, latestId, json, hash, lineCount);
        }

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Fail("Bản nháp vừa được ghi ở nơi khác. Thử lại.", ResultErrorCodes.Conflict);
        }

        return Result<ScriptWorkingCopySummaryDto>.Success(
            new ScriptWorkingCopySummaryDto(copy.BaseVersionId, copy.LineCount, copy.ContentHash, copy.UpdatedAt));
    }

    public async Task<Result<bool>> Handle(DiscardScriptWorkingCopyCommand cmd, CancellationToken ct)
    {
        var authorized = await ScriptLineRules.AuthorizeAsync(_db, _auth, cmd.UserId, cmd.ChapterId, null, ct);
        if (!authorized.IsSuccess) return Result<bool>.Failure(authorized.ErrorMessage!, authorized.ErrorCode!);

        var copy = await _db.ChapterScriptWorkingCopies.FirstOrDefaultAsync(w => w.ChapterId == cmd.ChapterId, ct);
        if (copy is null) return Result<bool>.Success(false);
        if (copy.WriterUserId != cmd.UserId && copy.BaseVersionId == await LatestVersionIdAsync(cmd.ChapterId, ct))
            return Result<bool>.Failure("Chỉ Writer tạo bản nháp mới bỏ được bản nháp này.", ResultErrorCodes.Forbidden);

        _db.ChapterScriptWorkingCopies.Remove(copy);
        await _db.SaveChangesAsync(ct);
        return Result<bool>.Success(true);
    }

    public async Task<Result<ScriptWorkingCopyDraftDto?>> Handle(GetScriptWorkingCopyDraftQuery q, CancellationToken ct)
    {
        var seriesId = await _db.Chapters.AsNoTracking().Where(c => c.Id == q.ChapterId).Select(c => (Guid?)c.SeriesId)
            .FirstOrDefaultAsync(ct);
        if (seriesId is null)
            return Result<ScriptWorkingCopyDraftDto?>.Failure($"Chapter {q.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);
        if (await _auth.GetSeriesMemberRoleAsync(q.UserId, seriesId.Value, ct) is null)
            return Result<ScriptWorkingCopyDraftDto?>.Failure("Bạn không phải thành viên của Series này.", ResultErrorCodes.Forbidden);

        var copy = await _db.ChapterScriptWorkingCopies.AsNoTracking().FirstOrDefaultAsync(w => w.ChapterId == q.ChapterId, ct);
        if (copy is null) return Result<ScriptWorkingCopyDraftDto?>.Success(null);

        var pages = JsonSerializer.Deserialize<List<ScriptTreePage>>(copy.ContentJson, Json) ?? [];
        return Result<ScriptWorkingCopyDraftDto?>.Success(new ScriptWorkingCopyDraftDto(
            copy.BaseVersionId, copy.BaseVersionId != await LatestVersionIdAsync(q.ChapterId, ct),
            copy.WriterUserId, copy.LineCount, copy.UpdatedAt, pages));
    }

    private Task<Guid?> LatestVersionIdAsync(Guid chapterId, CancellationToken ct) =>
        _db.ScriptVersions.AsNoTracking().Where(v => v.ChapterId == chapterId)
            .OrderByDescending(v => v.VersionNumber).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct);
}
