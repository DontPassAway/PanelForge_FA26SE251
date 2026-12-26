namespace PanelForge.Domain.Enums;

/// <summary>
/// Loại việc một người giữ trong Series (plan 41, SWS-D3/D10). Quyền trong Series tính từ các việc đang giữ,
/// không còn vai nghề ở cấp Studio hay bảng <c>series_members</c>.
/// </summary>
public enum WorkType
{
    Script,
    Artwork,
    Lettering,
    Translation,
    /// <summary>Duyệt sản xuất, duyệt dịch, khoá Canon Bible. Không gồm duyệt kịch bản (chỉ Producer, SWS-D9).</summary>
    Review
}

public static class WorkTypes
{
    /// <summary>Việc sản xuất: loại trừ với <see cref="WorkType.Review"/> trong cùng Series (SWS-D4, SWS-D10).</summary>
    public static bool IsProduction(this WorkType type) =>
        type is WorkType.Artwork or WorkType.Lettering or WorkType.Translation;

    /// <summary>Vai nghề cũ (công đoạn, lô, vai trên attribute) sang loại việc. Producer, Publisher, Member không có loại việc.</summary>
    public static WorkType? FromRole(WorkspaceRole role) => role switch
    {
        WorkspaceRole.Writer => WorkType.Script,
        WorkspaceRole.Artist => WorkType.Artwork,
        WorkspaceRole.Letterer => WorkType.Lettering,
        WorkspaceRole.Editor => WorkType.Review,
        _ => null
    };

    /// <summary>
    /// Loại việc đáp ứng một vai nghề trên cổng quyền. Người dịch trước đây mang vai Letterer, nên Letterer gồm cả Translation.
    /// </summary>
    public static IReadOnlyList<WorkType> SatisfyingRole(WorkspaceRole role) => role switch
    {
        WorkspaceRole.Writer => [WorkType.Script],
        WorkspaceRole.Artist => [WorkType.Artwork],
        WorkspaceRole.Letterer => [WorkType.Lettering, WorkType.Translation],
        WorkspaceRole.Editor => [WorkType.Review],
        _ => []
    };

    /// <summary>Vai nghề cũ tương ứng, cho các chỗ còn đọc một vai (GetSeriesMemberRoleAsync, AssignedRole của lô).</summary>
    public static WorkspaceRole ToRole(this WorkType type) => type switch
    {
        WorkType.Script => WorkspaceRole.Writer,
        WorkType.Artwork => WorkspaceRole.Artist,
        WorkType.Review => WorkspaceRole.Editor,
        _ => WorkspaceRole.Letterer
    };
}
