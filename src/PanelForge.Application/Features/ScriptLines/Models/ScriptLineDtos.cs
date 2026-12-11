using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.ScriptLines.Models;

/// <summary>Tạo nhanh mục nháp Series Bible từ bôi đen trong dòng kịch bản (BIB-12, 1A, 2A).</summary>
public sealed record NewDraftBibleEntryInput(
    string Name,
    BibleEntryCategory Category = BibleEntryCategory.Character
);

/// <summary>Tham chiếu Series Bible từ bôi đen trên dòng kịch bản (BIB-12, 1A, 2A).</summary>
public sealed record ScriptLineRefInput(
    string SurfaceText,
    Guid? BibleEntryId = null,
    NewDraftBibleEntryInput? NewDraft = null
);
