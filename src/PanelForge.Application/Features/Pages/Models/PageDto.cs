namespace PanelForge.Application.Features.Pages.Models;

public sealed record PageDto(
    Guid Id,
    Guid ChapterId,
    int PageNumber,
    string LayoutFormat,
    int WidthPx,
    int HeightPx,
    int Dpi,
    int ElementsCount,
    bool IsContentReady = false,
    DateTime? ContentReadyAt = null,
    Guid? ContentReadyById = null,
    bool HasAiInFinal = false,   // cờ AI theo trang: ảnh AI ở bước "điểm ảnh vào bản cuối" (luật 4)
    bool HasUneditedAi = false   // dấu "AI chưa sửa": version hiện hành của một khung/bước là ảnh AI dùng nguyên
);

public sealed record PageDetailDto(
    Guid Id,
    Guid ChapterId,
    int PageNumber,
    string LayoutFormat,
    int WidthPx,
    int HeightPx,
    int Dpi,
    long Version,
    int ActiveElementsCount,
    bool IsContentReady = false,
    DateTime? ContentReadyAt = null,
    Guid? ContentReadyById = null,
    bool HasAiInFinal = false,   // như PageDto (luật 4, TASK-425.24)
    bool HasUneditedAi = false
);

public sealed record PageContentHierarchyDto(
    Guid Id,
    Guid ChapterId,
    int PageNumber,
    string LayoutFormat,
    int WidthPx,
    int HeightPx,
    int Dpi,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    IReadOnlyList<PagePanelDetailDto> Panels,
    bool IsContentReady = false,
    DateTime? ContentReadyAt = null,
    Guid? ContentReadyById = null,
    bool HasAiInFinal = false,
    bool HasUneditedAi = false
);

public sealed record PagePanelDetailDto(
    Guid Id,
    Guid PageId,
    int PanelNumber,
    string BoundingBox,
    int ReadingOrder,
    Guid? CurrentStageId,
    DateTime CreatedAt,
    Guid? SceneId = null
);

public sealed record ReorderPageRequest(
    int NewPageNumber
);
