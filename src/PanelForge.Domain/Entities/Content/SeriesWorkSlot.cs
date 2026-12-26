using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// Một người giữ một loại việc trong Series (plan 41, thay <c>series_members</c>).
/// <see cref="IsDefault"/> = khe mặc định Producer đặt ở màn Phân việc. Dòng không mặc định do giao việc tự thêm, ghi lại
/// "từng giữ việc loại này" để vẫn xem và góp ý sau khi hết việc (SWS-D12).
/// Không xoá dòng nào: gỡ thì đặt <see cref="EndedAt"/>. Dòng Review còn lại sau khi kết thúc là dấu "đã từng Duyệt" (SWS-D5).
/// </summary>
public class SeriesWorkSlot : BaseEntity
{
    public Guid SeriesId { get; private set; }
    public Guid UserId { get; private set; }
    public WorkType WorkType { get; private set; }
    public bool IsDefault { get; private set; }
    public DateTime StartedAt { get; private set; }
    public DateTime? EndedAt { get; private set; }
    public Guid AssignedById { get; private set; }

    public bool IsActive => EndedAt is null;

    private SeriesWorkSlot() { }

    public static SeriesWorkSlot Create(Guid seriesId, Guid userId, WorkType workType, bool isDefault, Guid assignedById)
    {
        if (seriesId == Guid.Empty) throw new DomainException("Khe việc cần Series.");
        if (userId == Guid.Empty) throw new DomainException("Khe việc cần người giữ.");
        return new SeriesWorkSlot
        {
            SeriesId = seriesId,
            UserId = userId,
            WorkType = workType,
            IsDefault = isDefault,
            StartedAt = DateTime.UtcNow,
            AssignedById = assignedById
        };
    }

    /// <summary>Producer đưa người đang giữ dòng này vào khe mặc định.</summary>
    public void MarkDefault()
    {
        if (!IsActive) throw new DomainException("Khe việc đã kết thúc.");
        IsDefault = true;
    }

    public void End()
    {
        if (!IsActive) return;
        EndedAt = DateTime.UtcNow;
    }
}
