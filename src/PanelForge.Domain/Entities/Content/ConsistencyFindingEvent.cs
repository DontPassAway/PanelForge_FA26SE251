using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// Một lần đổi trạng thái của <see cref="ConsistencyFinding"/> (BR-01 append-only, BR-21): ai/khi nào/từ đâu sang đâu, kèm lý do.
/// Không sửa, không xoá (đăng ký trong AppendOnlyEntities của DbContext). <see cref="ByUserId"/> null = hệ thống (lượt kiểm lại).
/// </summary>
public class ConsistencyFindingEvent
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid FindingId { get; private set; }
    public ConsistencyFindingStatus FromStatus { get; private set; }
    public ConsistencyFindingStatus ToStatus { get; private set; }
    public string? Note { get; private set; }
    public Guid? ByUserId { get; private set; }
    public DateTime At { get; private set; }

    private ConsistencyFindingEvent() { }

    internal static ConsistencyFindingEvent Create(
        Guid findingId, ConsistencyFindingStatus from, ConsistencyFindingStatus to, string? note, Guid? byUserId, DateTime at) =>
        new() { FindingId = findingId, FromStatus = from, ToStatus = to, Note = note, ByUserId = byUserId, At = at };
}
