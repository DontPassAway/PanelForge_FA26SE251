using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Commands.UploadBibleReferenceImage;
using PanelForge.Application.Features.Bible.Commands.SetChapterCastRevision;
using PanelForge.Application.Features.Consistency.Common;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Commands.AddBibleEntryRevision;

public sealed record AddBibleEntryRevisionCommand(
    Guid SeriesId,
    Guid BibleEntryId,
    Guid UserId,
    string Summary,
    string? Name = null,
    string? Description = null,
    string? DetailsJson = null,
    string? ReferenceImageUrl = null,
    int? ExpectedVersionNumber = null,
    Guid? SupersedesRevisionId = null,
    string? SupersedeReason = null,
    string? StageName = null,
    Guid? ArtistUserId = null,
    BibleRevisionStatus? ReviewStatus = null,
    Guid? ChapterId = null,
    bool IsNewVariant = false,
    Guid? TargetRevisionId = null,
    string? Age = null,
    string? ArtistNotes = null,
    string? Subtitle = null,
    BiblePriority Priority = BiblePriority.Standard,
    bool StrictCheck = true,
    string? VariantLabel = null,
    string? BindTo = null
) : IRequest<Result<BibleEntryRevisionDto>>, ITransactionalCommand
{
    public string? EffectiveStageName => !string.IsNullOrWhiteSpace(StageName) ? StageName.Trim() : VariantLabel?.Trim();
}

public sealed class AddBibleEntryRevisionCommandHandler : IRequestHandler<AddBibleEntryRevisionCommand, Result<BibleEntryRevisionDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IAssetStorage _storage;
    private readonly IWorkspaceAuthorizationService? _auth;
    private readonly IChapterCastInheritanceResolver? _inheritanceResolver;

    public AddBibleEntryRevisionCommandHandler(
        IPanelForgeDbContext dbContext,
        IAssetStorage storage,
        IWorkspaceAuthorizationService? auth = null,
        IChapterCastInheritanceResolver? inheritanceResolver = null)
    {
        _dbContext = dbContext;
        _storage = storage;
        _auth = auth;
        _inheritanceResolver = inheritanceResolver;
    }

    public async Task<Result<BibleEntryRevisionDto>> Handle(AddBibleEntryRevisionCommand command, CancellationToken cancellationToken)
    {
        var bindTo = command.BindTo?.Trim().ToLowerInvariant();
        if (bindTo is not null and not "chapter" and not "panel")
            return Result<BibleEntryRevisionDto>.Failure("bindTo chỉ nhận 'chapter', 'panel' hoặc null.", ResultErrorCodes.Validation);
        if (bindTo is not null && command.ChapterId is null)
            return Result<BibleEntryRevisionDto>.Failure("chapterId là bắt buộc khi có bindTo.", ResultErrorCodes.Validation);

        // Q19/Q20: nội dung, biến thể và bản thay thế do Writer viết; ArtistUserId chỉ có khi SubmitBibleConcept chuyển tiếp
        // lần nộp concept kèm sửa nội dung, khi đó người gọi phải là Artist của Series (IMP-0.1).
        var requiredRole = command.ArtistUserId is not null ? WorkspaceRole.Artist : WorkspaceRole.Writer;
        if (_auth is not null && !await _auth.HasSeriesRoleAsync(command.UserId, command.SeriesId, [requiredRole], cancellationToken))
            return Result<BibleEntryRevisionDto>.Failure(
                $"Chỉ {requiredRole} của Series được thực hiện thao tác này trên Series Bible.", ResultErrorCodes.Forbidden);

        // Q20: Artist nộp Concept kèm sửa nội dung → SHA ảnh do server lấy từ kho Bible; kiểm trước mọi lần ghi
        string? conceptSha = null;
        if (command.ArtistUserId is not null && !string.IsNullOrWhiteSpace(command.ReferenceImageUrl))
        {
            var (found, sha) = await UploadBibleReferenceImageCommandHandler.ResolveShaAsync(
                _storage, command.SeriesId, command.ReferenceImageUrl, cancellationToken);
            if (!found)
                return Result<BibleEntryRevisionDto>.Failure(
                    UploadBibleReferenceImageCommandHandler.ConceptImageNotFound, ResultErrorCodes.Validation);
            conceptSha = sha;
        }

        var bibleId = await _dbContext.SeriesBibles
            .Where(b => b.SeriesId == command.SeriesId)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (bibleId == null)
        {
            return Result<BibleEntryRevisionDto>.Failure(
                $"Series {command.SeriesId} không tồn tại hoặc chưa có Series Bible.", ResultErrorCodes.NotFound);
        }

        var entry = await _dbContext.BibleEntries
            .Include(e => e.Revisions)
                .ThenInclude(r => r.Events)
            .FirstOrDefaultAsync(e => e.Id == command.BibleEntryId, cancellationToken);

        if (entry == null)
        {
            return Result<BibleEntryRevisionDto>.Failure(
                $"Mục Bible {command.BibleEntryId} không tồn tại.", ResultErrorCodes.NotFound);
        }

        if (entry.SeriesBibleId != bibleId.Value)
        {
            return Result<BibleEntryRevisionDto>.Failure(
                $"Mục Bible {command.BibleEntryId} không thuộc Series {command.SeriesId}.", ResultErrorCodes.NotFound);
        }

        var resolvedBibleId = bibleId.Value;

        // IMP-0.2: chương nhận bản thay thế phải thuộc đúng Series và kịch bản chưa Frozen (chương đã chốt giữ bản lúc chốt)
        decimal? chapterNumber = null;
        if (command.ChapterId is { } targetChapterId)
        {
            var chapter = await _dbContext.Chapters.AsNoTracking()
                .Where(c => c.Id == targetChapterId && c.SeriesId == command.SeriesId)
                .Select(c => new { c.ScriptStatus, c.IsScriptFrozen, c.ChapterNumber })
                .FirstOrDefaultAsync(cancellationToken);
            if (chapter == null)
                return Result<BibleEntryRevisionDto>.Failure(
                    $"Chương {targetChapterId} không thuộc Series {command.SeriesId}.", ResultErrorCodes.NotFound);
            if (chapter.ScriptStatus == ScriptStatus.Frozen || chapter.IsScriptFrozen)
                return Result<BibleEntryRevisionDto>.Failure(
                    "Kịch bản của chương đã chốt (Frozen); không đổi bản Bible gắn với chương này.", ResultErrorCodes.ScriptFrozen);
            chapterNumber = chapter.ChapterNumber;
        }

        Dictionary<Guid, Guid?>? bindingsBefore = null;
        if (bindTo == "chapter")
            bindingsBefore = await BibleChangeConsistency.SnapshotBindingsAsync(_dbContext, command.BibleEntryId, cancellationToken);

        // UC-04: phát hiện chỉnh sửa đồng thời (optimistic concurrency theo biến thể đích)
        string? targetStageForCheck = command.EffectiveStageName;
        if (command.SupersedesRevisionId is { } supIdCheck)
        {
            var sup = entry.Revisions.FirstOrDefault(r => r.Id == supIdCheck);
            if (sup != null) targetStageForCheck = sup.StageName;
        }
        else if (string.IsNullOrWhiteSpace(targetStageForCheck))
        {
            targetStageForCheck = (command.TargetRevisionId.HasValue
                ? entry.Revisions.FirstOrDefault(r => r.Id == command.TargetRevisionId.Value)
                : null)?.StageName ?? entry.GetDefaultVariantStageName();
        }
        var normTargetStage = BibleNameNormalizer.Normalize(targetStageForCheck ?? "Mặc định");
        var latestStageVersion = entry.Revisions
            .Where(r => string.Equals(BibleNameNormalizer.Normalize(r.StageName), normTargetStage, StringComparison.OrdinalIgnoreCase))
            .Select(r => (int?)r.VersionNumber)
            .Max() ?? 0;

        if (command.ExpectedVersionNumber.HasValue && !command.IsNewVariant && command.ExpectedVersionNumber.Value != latestStageVersion)
        {
            return Result<BibleEntryRevisionDto>.Failure(
                $"Xung đột phiên bản: bạn đang sửa từ version {command.ExpectedVersionNumber.Value} nhưng biến thể '{targetStageForCheck}' đã có version {latestStageVersion}. " +
                "Vui lòng tải lại nội dung mới nhất, đối chiếu thay đổi rồi gửi lại.",
                ResultErrorCodes.Conflict);
        }

        if (command.Name is not null && !string.Equals(command.Name.Trim(), entry.Name, StringComparison.Ordinal))
        {
            var trimmedNewName = command.Name.Trim();
            if (string.IsNullOrWhiteSpace(trimmedNewName))
            {
                return Result<BibleEntryRevisionDto>.Failure("Tên của mục Bible không được để trống.");
            }

            if (entry.HasLockedRevision)
            {
                return Result<BibleEntryRevisionDto>.Failure(
                    "Tên mục Bible không thể thay đổi sau khi đã có phiên bản khoá Canon (BR-02).",
                    ResultErrorCodes.Validation);
            }

            var normalizedNewName = BibleNameNormalizer.Normalize(trimmedNewName);
            var siblings = await _dbContext.BibleEntries
                .AsNoTracking()
                .Where(e => e.SeriesBibleId == resolvedBibleId && e.Id != entry.Id)
                .Select(e => new { e.Name, e.NormalizedName })
                .ToListAsync(cancellationToken);

            var conflict = siblings.FirstOrDefault(s =>
                string.Equals(s.NormalizedName, normalizedNewName, StringComparison.OrdinalIgnoreCase));
            if (conflict != null)
            {
                return Result<BibleEntryRevisionDto>.Failure(
                    $"Tên '{trimmedNewName}' đã trùng với mục '{conflict.Name}' trong Series Bible.",
                    ResultErrorCodes.Conflict);
            }

            entry.RenameBeforeFirstLock(trimmedNewName);
        }

        if (command.Description is not null && string.IsNullOrWhiteSpace(command.Description))
        {
            return Result<BibleEntryRevisionDto>.Failure("Mô tả của mục Bible không được để trống.");
        }

        var displaySnapshot = BibleEntrySnapshot.From(entry, entry.GetDisplayRevision());
        var name = entry.Name;
        var description = string.IsNullOrWhiteSpace(command.Description) ? displaySnapshot.Description : command.Description.Trim();
        if (!string.IsNullOrWhiteSpace(command.Subtitle))
        {
            description = $"({command.Subtitle.Trim()}) {description}";
        }

        string detailsJson;
        if (!string.IsNullOrWhiteSpace(command.Age) || !string.IsNullOrWhiteSpace(command.ArtistNotes))
        {
            detailsJson = BibleDetailsParser.Serialize(
                command.Age ?? displaySnapshot.Age,
                command.ArtistNotes ?? displaySnapshot.ArtistNotes);
        }
        else if (!string.IsNullOrWhiteSpace(command.DetailsJson))
        {
            detailsJson = BibleDetailsParser.NormalizeJson(command.DetailsJson);
        }
        else
        {
            detailsJson = displaySnapshot.DetailsJson;
        }

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(description))
        {
            return Result<BibleEntryRevisionDto>.Failure("Tên và mô tả của mục Bible không được để trống.");
        }

        string? stageName;
        var summary = command.Summary;

        if (command.IsNewVariant)
        {
            var rawLabel = command.EffectiveStageName;
            if (string.IsNullOrWhiteSpace(rawLabel) || string.IsNullOrEmpty(BibleNameNormalizer.Normalize(rawLabel)))
            {
                return Result<BibleEntryRevisionDto>.Failure(
                    "Tên biến thể mới (stage_name / variant_label) không được để trống.", ResultErrorCodes.Validation);
            }

            var cleanLabel = rawLabel.Trim();
            if (cleanLabel.Length > 100)
            {
                return Result<BibleEntryRevisionDto>.Failure(
                    "Tên biến thể tối đa 100 ký tự.", ResultErrorCodes.Validation);
            }

            if (entry.HasVariant(cleanLabel))
            {
                return Result<BibleEntryRevisionDto>.Failure(
                    $"Biến thể '{cleanLabel}' đã tồn tại và đang hoạt động trong mục Bible '{entry.Name}'.", ResultErrorCodes.Conflict);
            }

            stageName = cleanLabel;
            if (string.IsNullOrWhiteSpace(summary))
                summary = $"Tạo biến thể mới: {stageName}";
        }
        else if (command.SupersedesRevisionId.HasValue)
        {
            var superseded = entry.Revisions.FirstOrDefault(r => r.Id == command.SupersedesRevisionId.Value);
            if (superseded == null)
            {
                return Result<BibleEntryRevisionDto>.Failure(
                    $"Revision {command.SupersedesRevisionId.Value} không tồn tại trong mục Bible {entry.Id}.",
                    ResultErrorCodes.NotFound);
            }

            if (!superseded.IsLocked)
            {
                return Result<BibleEntryRevisionDto>.Failure(
                    $"Chỉ có thể thay thế (supersede) một phiên bản đã khoá Canon. Bản v{superseded.VersionNumber} đang ở trạng thái {superseded.ReviewStatus}.",
                    ResultErrorCodes.Conflict);
            }

            if (entry.IsRevisionSuperseded(superseded))
            {
                return Result<BibleEntryRevisionDto>.Failure(
                    $"Bản khoá v{superseded.VersionNumber} đã được thay thế trước đó.",
                    ResultErrorCodes.Conflict);
            }

            var reason = command.SupersedeReason?.Trim();
            if (string.IsNullOrWhiteSpace(reason))
            {
                return Result<BibleEntryRevisionDto>.Failure(
                    "Lý do thay thế bản khoá là bắt buộc.", ResultErrorCodes.Validation);
            }

            if (!string.IsNullOrWhiteSpace(command.EffectiveStageName) &&
                !string.Equals(command.EffectiveStageName.Trim(), superseded.StageName ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                return Result<BibleEntryRevisionDto>.Failure(
                    $"Bản thay thế phải thuộc cùng biến thể ('{superseded.StageName ?? "mặc định"}').",
                    ResultErrorCodes.Conflict);
            }

            stageName = superseded.StageName;
            summary = $"Thay thế bản khoá v{superseded.VersionNumber}: {reason}";
        }
        else
        {
            var baseRevision = (command.TargetRevisionId.HasValue
                ? entry.Revisions.FirstOrDefault(r => r.Id == command.TargetRevisionId.Value)
                : null)
                ?? (command.ExpectedVersionNumber.HasValue
                    ? entry.Revisions.FirstOrDefault(r => r.VersionNumber == command.ExpectedVersionNumber.Value)
                    : null)
                ?? entry.GetDisplayRevision();

            if (baseRevision != null && baseRevision.IsLocked)
            {
                return Result<BibleEntryRevisionDto>.Failure(
                    "Phiên bản đã khoá Canon không thể sửa trực tiếp; muốn thay đổi thiết kế phải dùng /supersede.",
                    ResultErrorCodes.Conflict);
            }

            var baseStageName = baseRevision?.StageName ?? "Mặc định";
            if (command.EffectiveStageName is not null)
            {
                var normalizedSent = BibleNameNormalizer.Normalize(command.EffectiveStageName);
                var normalizedBase = BibleNameNormalizer.Normalize(baseStageName);
                if (!string.Equals(normalizedSent, normalizedBase, StringComparison.OrdinalIgnoreCase))
                {
                    return Result<BibleEntryRevisionDto>.Failure(
                        "Không thể thay đổi tên biến thể khi sửa nội dung. Để tạo biến thể mới, vui lòng dùng thao tác tạo biến thể.",
                        ResultErrorCodes.Conflict);
                }
            }

            stageName = baseStageName;
        }

        var snapshotObj = new
        {
            entry.Id,
            Name = name,
            Description = description,
            DetailsJson = detailsJson,
            ReferenceImageUrl = command.ReferenceImageUrl?.Trim(),
            StageName = stageName?.Trim()
        };
        var snapshotJson = JsonSerializer.Serialize(snapshotObj);
        var contentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshotJson)));

        BibleEntryRevision revision;
        var isNewRevision = command.IsNewVariant || command.SupersedesRevisionId.HasValue;

        if (isNewRevision)
        {
            var reviewStatus = command.SupersedesRevisionId.HasValue
                ? BibleRevisionStatus.Draft
                : (command.ReviewStatus is BibleRevisionStatus.ConceptSubmitted or null ? BibleRevisionStatus.Draft : command.ReviewStatus.Value);

            revision = entry.AddRevision(
                summary: summary,
                snapshotJson: snapshotJson,
                contentHash: contentHash,
                authorId: command.UserId,
                associatedChapterId: command.ChapterId,
                isInitialVersion: false,
                stageName: stageName,
                artistUserId: command.ArtistUserId,
                reviewStatus: reviewStatus,
                supersedesRevisionId: command.SupersedesRevisionId
            );

            _dbContext.BibleEntryRevisions.Add(revision);
        }
        else
        {
            // Sửa nháp Draft hiện tại: cập nhật nội dung trên chính revision, giữ nguyên VersionNumber và RevisionId
            var targetDraft = (command.TargetRevisionId.HasValue
                ? entry.Revisions.FirstOrDefault(r => r.Id == command.TargetRevisionId.Value)
                : null)
                ?? (command.ExpectedVersionNumber.HasValue
                    ? entry.Revisions.FirstOrDefault(r => r.VersionNumber == command.ExpectedVersionNumber.Value)
                    : null)
                ?? entry.GetDisplayRevision();

            if (targetDraft == null)
            {
                return Result<BibleEntryRevisionDto>.Failure("Không tìm thấy bản nháp để cập nhật.", ResultErrorCodes.NotFound);
            }

            if (string.IsNullOrWhiteSpace(summary))
                summary = $"Cập nhật nội dung: {stageName}";

            try
            {
                targetDraft.UpdateDraft(summary, snapshotJson, contentHash, command.UserId, stageName);
            }
            catch (InvalidOperationException ex)
            {
                return Result<BibleEntryRevisionDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
            }
            revision = targetDraft;
        }

        ChapterCastRevisionChange.Applied? chapterChange = null;
        if (bindTo == "chapter")
        {
            if (_inheritanceResolver is null)
                return Result<BibleEntryRevisionDto>.Failure("Không thể tính kế thừa bản Bible cho chương.", ResultErrorCodes.Validation);

            var change = await new ChapterCastRevisionChange(_dbContext, _inheritanceResolver)
                .ApplyAsync(command.ChapterId!.Value, entry.Id, revision.Id, command.UserId, cancellationToken);
            if (!change.IsSuccess)
                return Result<BibleEntryRevisionDto>.Failure(change.ErrorMessage!, change.ErrorCode);
            chapterChange = change.Value;
        }

        if (command.SupersedesRevisionId is not null && command.ChapterId is { } chapterId)
        {
            var binding = await _dbContext.ChapterBibleBindings
                .FirstOrDefaultAsync(b => b.ChapterId == chapterId && b.BibleEntryId == entry.Id, cancellationToken);
            if (binding != null)
            {
                binding.UpdateBinding(revision.Id, binding.Source, chosenByWriter: true, boundById: command.UserId);
            }
            else
            {
                _dbContext.ChapterBibleBindings.Add(
                    ChapterBibleBinding.Create(chapterId, entry.Id, revision.Id, ChapterBibleBindingSource.Highlight, chosenByWriter: true, isCrowdAtBind: entry.IsCrowd, boundById: command.UserId));
            }
        }

        entry.UpdatedBy = command.UserId.ToString();
        if (command.IsNewVariant)
            await BibleNotifications.NotifyVariantCreatedAsync(
                _dbContext, command.SeriesId, entry, stageName!, chapterNumber, command.UserId, cancellationToken);
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsVersionUniqueViolation(ex))
        {
            // Hai người lưu cùng lúc: cả hai cùng tính ra version N+1, unique index chặn người thứ hai.
            return Result<BibleEntryRevisionDto>.Failure(
                "Xung đột phiên bản: một người khác vừa lưu thay đổi cho mục này. Vui lòng tải lại và thử lại.",
                ResultErrorCodes.Conflict);
        }

        if (chapterChange is not null)
        {
            await BibleChangeConsistency.ReconcileAsync(
                _dbContext,
                chapterChange.Chapter.SeriesId,
                entry.Id,
                entry.Name,
                $"đổi bản dùng từ Chương {chapterChange.Chapter.ChapterNumber:0.##}",
                bindingsBefore!,
                command.UserId,
                cancellationToken);
        }

        // Artist nộp Concept kèm sửa nội dung: phiên bản mới bắt đầu Draft rồi ghi sự kiện nộp Concept như mọi lần nộp khác.
        // Ghi sự kiện SAU khi phiên bản đã lưu: revision.CurrentConceptEventId trỏ tới event, event trỏ ngược về revision,
        // nên thêm cả hai trong cùng một SaveChanges thì EF Core báo vòng phụ thuộc (500).
        // Nếu lần lưu này lỗi, phiên bản vẫn ở Draft trong hàng đợi vẽ và Artist nộp lại được.
        if (command.ArtistUserId is { } artistId && !string.IsNullOrWhiteSpace(command.ReferenceImageUrl))
        {
            revision.SubmitConcept(artistId, command.ReferenceImageUrl, summary, conceptSha);
            await BibleNotifications.NotifyConceptSubmittedAsync(_dbContext, command.SeriesId, entry, artistId, cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        return Result<BibleEntryRevisionDto>.Success(BibleEntryRevisionDto.From(revision));
    }

    // Summary là varchar(500): chừa chỗ cho tiền tố "Thay thế bản khoá vN: "
    private const int MaxSupersedeReasonLength = 400;

    private static bool IsVersionUniqueViolation(DbUpdateException ex)
        => DbErrors.IsUniqueViolation(ex, "ix_bible_entry_revisions_bible_entry_id_stage_version")
           || DbErrors.IsUniqueViolation(ex, "ix_bible_entry_revisions_bible_entry_id_version");
}
