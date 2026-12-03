using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.SfxLibrary.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SfxLibrary.Commands;

public sealed record CreateSfxEntryCommand(
    string Key, SfxCategory Category, int Intensity, string? UsageNote, IReadOnlyList<SfxVariantRequest> Variants)
    : IRequest<Result<SfxEntryDto>>;

public sealed record UpdateSfxEntryCommand(
    Guid Id, int ExpectedVersion, SfxCategory Category, int Intensity, string? UsageNote,
    IReadOnlyList<SfxVariantRequest> Variants)
    : IRequest<Result<SfxEntryDto>>;

/// <summary>Lưu trữ hoặc mở lại mục kho. Không xoá cứng vì SFX đã đặt có thể còn trỏ tới (plan 14 §3.0).</summary>
public sealed record SetSfxEntryArchivedCommand(Guid Id, int ExpectedVersion, bool Archived)
    : IRequest<Result<SfxEntryDto>>;

public sealed class SfxEntryCommandHandlers(IPanelForgeDbContext db) :
    IRequestHandler<CreateSfxEntryCommand, Result<SfxEntryDto>>,
    IRequestHandler<UpdateSfxEntryCommand, Result<SfxEntryDto>>,
    IRequestHandler<SetSfxEntryArchivedCommand, Result<SfxEntryDto>>
{
    public async Task<Result<SfxEntryDto>> Handle(CreateSfxEntryCommand cmd, CancellationToken ct)
    {
        SfxEntry entry;
        try
        {
            entry = SfxEntry.Create(cmd.Key, cmd.Category, cmd.Intensity, cmd.UsageNote,
                (cmd.Variants ?? []).Select(v => v.ToInput()).ToList());
        }
        catch (ArgumentException ex)
        {
            return Result<SfxEntryDto>.Failure(ex.Message);
        }

        if (await db.SfxEntries.AnyAsync(e => e.Key == entry.Key, ct))
            return Result<SfxEntryDto>.Failure($"Khoá SFX '{entry.Key}' đã có.", ResultErrorCodes.Conflict);

        db.SfxEntries.Add(entry);
        await db.SaveChangesAsync(ct);
        return Result<SfxEntryDto>.Success(entry.ToDto());
    }

    public async Task<Result<SfxEntryDto>> Handle(UpdateSfxEntryCommand cmd, CancellationToken ct)
    {
        var (entry, error) = await LoadAsync(cmd.Id, cmd.ExpectedVersion, ct);
        if (entry is null) return error!;
        try
        {
            entry.Update(cmd.Category, cmd.Intensity, cmd.UsageNote,
                (cmd.Variants ?? []).Select(v => v.ToInput()).ToList());
        }
        catch (ArgumentException ex)
        {
            return Result<SfxEntryDto>.Failure(ex.Message);
        }
        return await SaveAsync(entry, ct);
    }

    public async Task<Result<SfxEntryDto>> Handle(SetSfxEntryArchivedCommand cmd, CancellationToken ct)
    {
        var (entry, error) = await LoadAsync(cmd.Id, cmd.ExpectedVersion, ct);
        if (entry is null) return error!;
        entry.SetArchived(cmd.Archived);
        return await SaveAsync(entry, ct);
    }

    private async Task<(SfxEntry? Entry, Result<SfxEntryDto>? Error)> LoadAsync(Guid id, int expectedVersion, CancellationToken ct)
    {
        var entry = await db.SfxEntries.Include(e => e.Variants).FirstOrDefaultAsync(e => e.Id == id, ct);
        if (entry is null)
            return (null, Result<SfxEntryDto>.Failure("Không tìm thấy mục SFX.", ResultErrorCodes.NotFound));
        if (entry.Version != expectedVersion)
            return (null, Result<SfxEntryDto>.Failure(
                "Mục SFX vừa được người khác sửa. Tải lại rồi sửa tiếp.", ResultErrorCodes.Conflict));
        return (entry, null);
    }

    private async Task<Result<SfxEntryDto>> SaveAsync(SfxEntry entry, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<SfxEntryDto>.Failure(
                "Mục SFX vừa được người khác sửa. Tải lại rồi sửa tiếp.", ResultErrorCodes.Conflict);
        }
        return Result<SfxEntryDto>.Success(entry.ToDto());
    }
}
