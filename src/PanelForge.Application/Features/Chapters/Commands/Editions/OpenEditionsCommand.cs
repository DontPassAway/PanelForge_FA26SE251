using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>Một ngôn ngữ trong lệnh mở nhiều ấn bản: người dịch và hạn riêng (Q49b).</summary>
public sealed record OpenEditionItem(string LanguageCode, Guid AssigneeUserId, DateTime? DueDate = null);

/// <summary>Lỗi của một ngôn ngữ khi mở nhiều ấn bản; trả trong <c>errors</c> để FE chỉ đúng dòng hỏng.</summary>
public sealed record OpenEditionError(string LanguageCode, string Code, string Error);

/// <summary>
/// TASK-56.2 (Q49b): Producer mở nhiều ấn bản dịch của một chương trong một lần. Tất cả hoặc không: một ngôn ngữ lỗi thì
/// không ấn bản nào được mở. Sau khi mở, mỗi ấn bản đi riêng theo máy trạng thái D5.
/// </summary>
public sealed record OpenEditionsCommand(Guid ChapterId, IReadOnlyList<OpenEditionItem> Items, Guid UserId)
    : IRequest<Result<IReadOnlyList<ChapterEditionDto>>>;

public sealed class OpenEditionsCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    : IRequestHandler<OpenEditionsCommand, Result<IReadOnlyList<ChapterEditionDto>>>
{
    public async Task<Result<IReadOnlyList<ChapterEditionDto>>> Handle(OpenEditionsCommand cmd, CancellationToken ct)
    {
        static Result<IReadOnlyList<ChapterEditionDto>> Fail(string msg, string code, IReadOnlyList<OpenEditionError>? errors = null) =>
            Result<IReadOnlyList<ChapterEditionDto>>.Failure(msg, code, errors);

        if (cmd.Items is null || cmd.Items.Count == 0)
            return Fail("Chọn ít nhất một ngôn ngữ dịch.", ResultErrorCodes.Validation);

        var chapter = await db.Chapters.Include(c => c.Series).FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null)
            return Fail("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (!await EditionWorkGuard.IsSeriesProducerAsync(db, chapter.Series.WorkspaceId, chapter.SeriesId, cmd.UserId, ct))
            return Fail("Chỉ Producer mở được ấn bản dịch.", ResultErrorCodes.Forbidden);

        var errors = new List<OpenEditionError>();
        var seen = new HashSet<string>();
        var opening = new List<(EditionWorkContext Ctx, OpenEditionItem Item)>();
        foreach (var item in cmd.Items)
        {
            var label = item.LanguageCode?.Trim() ?? "";
            if (ContentLanguages.Normalize(label) is { } code && !string.IsNullOrEmpty(label) && !seen.Add(code))
            {
                errors.Add(new(code, ResultErrorCodes.Validation, $"Ngôn ngữ '{code}' được chọn hai lần."));
                continue;
            }

            var loaded = await EditionWorkGuard.LoadAsync(db, cmd.ChapterId, item.LanguageCode, ct, allowPreProduction: true);
            if (!loaded.IsSuccess)
            {
                errors.Add(new(label, loaded.ErrorCode ?? ResultErrorCodes.Validation, loaded.ErrorMessage!));
                continue;
            }
            var ctx = loaded.Value!;
            if (await EditionOpening.ValidateAsync(db, ctx, item.AssigneeUserId, item.DueDate, cmd.UserId, ct) is { } invalid)
            {
                errors.Add(new(ctx.Language, invalid.Code, invalid.Message));
                continue;
            }
            opening.Add((ctx, item));
        }

        if (errors.Count > 0)
            return Fail(
                string.Join(" ", errors.Select(e => $"[{e.LanguageCode}] {e.Error}")),
                errors.Any(e => e.Code == ResultErrorCodes.Validation) ? ResultErrorCodes.Validation
                    : errors.Any(e => e.Code == ResultErrorCodes.WorkConflict) ? ResultErrorCodes.WorkConflict : ResultErrorCodes.Conflict,
                errors);

        foreach (var (ctx, item) in opening)
        {
            if (await EditionOpening.OpenAsync(db, pages, ctx, item.AssigneeUserId, item.DueDate, cmd.UserId, ct) is { } failed)
                return Fail($"[{ctx.Language}] {failed.Message}", failed.Code,
                    [new OpenEditionError(ctx.Language, failed.Code, failed.Message)]);
        }
        await db.SaveChangesAsync(ct);

        var assigneeIds = opening.Select(o => o.Item.AssigneeUserId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => assigneeIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return Result<IReadOnlyList<ChapterEditionDto>>.Success(opening
            .Select(o => ChapterEditionMapping.ToDto(o.Ctx.Edition, assigneeName: names.GetValueOrDefault(o.Item.AssigneeUserId),
                originalLanguage: chapter.Series.OriginalLanguage))
            .ToList());
    }
}
