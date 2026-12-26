using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.UnitTests;

/// <summary>Plan 41: dựng khe việc mặc định từ vai nghề cũ cho dữ liệu test.</summary>
public static class TestSlot
{
    public static SeriesWorkSlot Of(Guid seriesId, Guid userId, WorkspaceRole role) =>
        SeriesWorkSlot.Create(seriesId, userId,
            WorkTypes.FromRole(role) ?? throw new ArgumentException($"{role} không có loại việc", nameof(role)),
            isDefault: true, Guid.Empty);
}
