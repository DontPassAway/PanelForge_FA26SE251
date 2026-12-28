using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Workspaces;

/// <summary>SWS-D18: ngày nghỉ của Studio, không tính vào ngày làm việc và không gửi bản tin đầu ngày.</summary>
public sealed class StudioHoliday
{
    public const int MaxNameLength = 200;

    public Guid Id { get; private set; }
    public Guid WorkspaceId { get; private set; }
    public DateOnly Date { get; private set; }
    public string Name { get; private set; } = null!;

    private StudioHoliday() { }

    public static StudioHoliday Create(Guid workspaceId, DateOnly date, string name)
    {
        if (workspaceId == Guid.Empty) throw new DomainException("Thiếu Studio.");
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxNameLength)
            throw new DomainException($"Tên ngày nghỉ phải từ 1 đến {MaxNameLength} ký tự.");

        return new StudioHoliday
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            Date = date,
            Name = trimmed
        };
    }
}
