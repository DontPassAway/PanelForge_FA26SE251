using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Application.Features.Workspaces.Schedule;

/// <summary>Plan 43 D4 (SWS-D18/D19): lịch làm việc của Studio. Chỉ Owner/Producer xem và sửa.</summary>
public sealed record WorkspaceScheduleDto(string TimeZone, int DigestHour, bool SkipWeekends);

public sealed record StudioHolidayDto(Guid Id, DateOnly Date, string Name);

public sealed record UpdateWorkspaceScheduleRequest(string TimeZone, int DigestHour, bool SkipWeekends);

public sealed record AddStudioHolidayRequest(DateOnly Date, string? Name);

internal static class StudioScheduleAccess
{
    public const string ForbiddenMessage = "Chỉ Chủ sở hữu hoặc Producer mới chỉnh lịch làm việc của Studio.";
    public const string DefaultHolidayName = "Ngày nghỉ";

    public static Task<bool> CanManageAsync(IWorkspaceAuthorizationService auth, Guid userId, Guid workspaceId, CancellationToken ct)
        => auth.IsOwnerOrProducerAsync(userId, workspaceId, ct);

    public static async Task<IReadOnlyList<StudioHolidayDto>> ListAsync(IPanelForgeDbContext db, Guid workspaceId, CancellationToken ct)
        => await db.StudioHolidays
            .Where(h => h.WorkspaceId == workspaceId)
            .OrderBy(h => h.Date)
            .Select(h => new StudioHolidayDto(h.Id, h.Date, h.Name))
            .ToListAsync(ct);
}

public sealed record UpdateWorkspaceScheduleCommand(Guid UserId, Guid WorkspaceId, string TimeZone, int DigestHour, bool SkipWeekends)
    : IRequest<Result<WorkspaceScheduleDto>>;

public sealed class UpdateWorkspaceScheduleCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<UpdateWorkspaceScheduleCommand, Result<WorkspaceScheduleDto>>
{
    public async Task<Result<WorkspaceScheduleDto>> Handle(UpdateWorkspaceScheduleCommand command, CancellationToken ct)
    {
        if (!await StudioScheduleAccess.CanManageAsync(auth, command.UserId, command.WorkspaceId, ct))
            return Result<WorkspaceScheduleDto>.Failure(StudioScheduleAccess.ForbiddenMessage, ResultErrorCodes.Forbidden);

        var workspace = await db.StudioWorkspaces.FirstOrDefaultAsync(w => w.Id == command.WorkspaceId, ct);
        if (workspace is null)
            return Result<WorkspaceScheduleDto>.Failure("Workspace không tồn tại.", ResultErrorCodes.NotFound);

        try
        {
            workspace.SetSchedule(command.TimeZone, command.DigestHour, command.SkipWeekends);
        }
        catch (DomainException ex)
        {
            return Result<WorkspaceScheduleDto>.Failure(ex.Message, ResultErrorCodes.Validation);
        }

        await db.SaveChangesAsync(ct);
        return Result<WorkspaceScheduleDto>.Success(new WorkspaceScheduleDto(workspace.TimeZone, workspace.DigestHour, workspace.SkipWeekends));
    }
}

public sealed record GetStudioHolidaysQuery(Guid UserId, Guid WorkspaceId) : IRequest<Result<IReadOnlyList<StudioHolidayDto>>>;

public sealed class GetStudioHolidaysQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<GetStudioHolidaysQuery, Result<IReadOnlyList<StudioHolidayDto>>>
{
    public async Task<Result<IReadOnlyList<StudioHolidayDto>>> Handle(GetStudioHolidaysQuery query, CancellationToken ct)
    {
        if (!await StudioScheduleAccess.CanManageAsync(auth, query.UserId, query.WorkspaceId, ct))
            return Result<IReadOnlyList<StudioHolidayDto>>.Failure(StudioScheduleAccess.ForbiddenMessage, ResultErrorCodes.Forbidden);

        return Result<IReadOnlyList<StudioHolidayDto>>.Success(await StudioScheduleAccess.ListAsync(db, query.WorkspaceId, ct));
    }
}

public sealed record AddStudioHolidayCommand(Guid UserId, Guid WorkspaceId, DateOnly Date, string? Name) : IRequest<Result<StudioHolidayDto>>;

public sealed class AddStudioHolidayCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<AddStudioHolidayCommand, Result<StudioHolidayDto>>
{
    public async Task<Result<StudioHolidayDto>> Handle(AddStudioHolidayCommand command, CancellationToken ct)
    {
        if (!await StudioScheduleAccess.CanManageAsync(auth, command.UserId, command.WorkspaceId, ct))
            return Result<StudioHolidayDto>.Failure(StudioScheduleAccess.ForbiddenMessage, ResultErrorCodes.Forbidden);

        if (await db.StudioHolidays.AnyAsync(h => h.WorkspaceId == command.WorkspaceId && h.Date == command.Date, ct))
            return Result<StudioHolidayDto>.Failure($"Ngày {command.Date:dd/MM/yyyy} đã là ngày nghỉ.", ResultErrorCodes.Conflict);

        StudioHoliday holiday;
        try
        {
            holiday = StudioHoliday.Create(command.WorkspaceId, command.Date,
                string.IsNullOrWhiteSpace(command.Name) ? StudioScheduleAccess.DefaultHolidayName : command.Name);
        }
        catch (DomainException ex)
        {
            return Result<StudioHolidayDto>.Failure(ex.Message, ResultErrorCodes.Validation);
        }

        db.StudioHolidays.Add(holiday);
        await db.SaveChangesAsync(ct);
        return Result<StudioHolidayDto>.Success(new StudioHolidayDto(holiday.Id, holiday.Date, holiday.Name));
    }
}

public sealed record DeleteStudioHolidayCommand(Guid UserId, Guid WorkspaceId, Guid HolidayId) : IRequest<Result<bool>>;

public sealed class DeleteStudioHolidayCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<DeleteStudioHolidayCommand, Result<bool>>
{
    public async Task<Result<bool>> Handle(DeleteStudioHolidayCommand command, CancellationToken ct)
    {
        if (!await StudioScheduleAccess.CanManageAsync(auth, command.UserId, command.WorkspaceId, ct))
            return Result<bool>.Failure(StudioScheduleAccess.ForbiddenMessage, ResultErrorCodes.Forbidden);

        var holiday = await db.StudioHolidays
            .FirstOrDefaultAsync(h => h.Id == command.HolidayId && h.WorkspaceId == command.WorkspaceId, ct);
        if (holiday is null)
            return Result<bool>.Failure("Không tìm thấy ngày nghỉ.", ResultErrorCodes.NotFound);

        db.StudioHolidays.Remove(holiday);
        await db.SaveChangesAsync(ct);
        return Result<bool>.Success(true);
    }
}

/// <summary>Thêm lễ Việt Nam của một năm, bỏ qua ngày Studio đã có. Trả danh sách ngày nghỉ sau khi điền.</summary>
public sealed record FillVietnamHolidaysCommand(Guid UserId, Guid WorkspaceId, int Year) : IRequest<Result<IReadOnlyList<StudioHolidayDto>>>;

public sealed class FillVietnamHolidaysCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<FillVietnamHolidaysCommand, Result<IReadOnlyList<StudioHolidayDto>>>
{
    public async Task<Result<IReadOnlyList<StudioHolidayDto>>> Handle(FillVietnamHolidaysCommand command, CancellationToken ct)
    {
        if (!await StudioScheduleAccess.CanManageAsync(auth, command.UserId, command.WorkspaceId, ct))
            return Result<IReadOnlyList<StudioHolidayDto>>.Failure(StudioScheduleAccess.ForbiddenMessage, ResultErrorCodes.Forbidden);
        if (command.Year is < 2000 or > 2100)
            return Result<IReadOnlyList<StudioHolidayDto>>.Failure("Năm phải từ 2000 đến 2100.", ResultErrorCodes.Validation);

        var existing = (await db.StudioHolidays
            .Where(h => h.WorkspaceId == command.WorkspaceId)
            .Select(h => h.Date)
            .ToListAsync(ct)).ToHashSet();

        foreach (var (date, name) in VietnamHolidays.For(command.Year))
            if (existing.Add(date))
                db.StudioHolidays.Add(StudioHoliday.Create(command.WorkspaceId, date, name));

        await db.SaveChangesAsync(ct);
        return Result<IReadOnlyList<StudioHolidayDto>>.Success(await StudioScheduleAccess.ListAsync(db, command.WorkspaceId, ct));
    }
}

/// <summary>
/// Lễ cố định theo dương lịch, cộng Tết Nguyên đán và Giỗ Tổ viết sẵn cho 2026–2028 (không tính âm lịch).
/// ponytail: bảng âm lịch cứng, thêm năm mới vào <see cref="LunarByYear"/> khi cần.
/// </summary>
internal static class VietnamHolidays
{
    private static readonly Dictionary<int, (DateOnly TetEve, DateOnly HungKings)> LunarByYear = new()
    {
        [2026] = (new DateOnly(2026, 2, 16), new DateOnly(2026, 4, 26)),
        [2027] = (new DateOnly(2027, 2, 5), new DateOnly(2027, 4, 16)),
        [2028] = (new DateOnly(2028, 1, 25), new DateOnly(2028, 4, 4)),
    };

    public static IEnumerable<(DateOnly Date, string Name)> For(int year)
    {
        yield return (new DateOnly(year, 1, 1), "Tết Dương lịch");
        if (LunarByYear.TryGetValue(year, out var lunar))
        {
            // Nghỉ Tết 5 ngày: ngày cuối năm âm lịch và mùng 1 đến mùng 4.
            yield return (lunar.TetEve, "Tết Nguyên đán (cuối năm)");
            for (var i = 1; i <= 4; i++)
                yield return (lunar.TetEve.AddDays(i), $"Tết Nguyên đán (mùng {i})");
            yield return (lunar.HungKings, "Giỗ Tổ Hùng Vương");
        }
        yield return (new DateOnly(year, 4, 30), "Ngày Thống nhất");
        yield return (new DateOnly(year, 5, 1), "Quốc tế Lao động");
        yield return (new DateOnly(year, 9, 2), "Quốc khánh");
    }
}
