using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiAgents.Common;

/// <summary>Panel của một layout đã áp dụng, đọc từ mapping của ContentRevision(Layout): layout (page, panel) ↔ Page/Panel thật trong DB.</summary>
internal sealed record MappedPanel(
    int LayoutPageNumber, int PageNumber, Guid PageId, int PanelNumber, Guid PanelId, IReadOnlyList<Guid> SourceScriptLineIds);

internal static class AiLayoutMapping
{
    public static IReadOnlyList<MappedPanel> Read(string mappingJson)
    {
        var result = new List<MappedPanel>();
        try
        {
            using var doc = JsonDocument.Parse(mappingJson);
            if (!doc.RootElement.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array) return result;
            foreach (var page in pages.EnumerateArray())
            {
                var layoutPage = page.GetProperty("layoutPageNumber").GetInt32();
                var pageNumber = page.GetProperty("pageNumber").GetInt32();
                var pageId = page.GetProperty("pageId").GetGuid();
                foreach (var panel in page.GetProperty("panels").EnumerateArray())
                {
                    var lines = panel.GetProperty("sourceScriptLineIds").EnumerateArray().Select(e => e.GetGuid()).ToList();
                    result.Add(new MappedPanel(layoutPage, pageNumber, pageId,
                        panel.GetProperty("panelNumber").GetInt32(), panel.GetProperty("panelId").GetGuid(), lines));
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return [];   // mapping hỏng → coi như không có layout dùng được; không đoán
        }
        return result;
    }
}

/// <summary>Kết quả kiểm tra assignment của người gọi trong Chapter (vai trò khác Producer).</summary>
internal sealed record AssignmentGate(bool RoleHasAssignments, string? BlockedReason)
{
    public static readonly AssignmentGate Open = new(false, null);
}

/// <summary>
/// Dữ kiện do CODE đọc từ DB để quyết định ai được chạy workflow nào và còn thiếu điều kiện gì:
/// membership + vai trò, AI bật cho Workspace, trạng thái Chapter (khoá), assignment của người gọi, và context kịch bản của chương.
/// Dùng chung cho RunWorkflow (chặn thật) và API availability (báo cho Frontend) nên hai nơi không thể lệch nhau.
/// </summary>
internal sealed record AiWorkflowFacts(
    Guid WorkspaceId,
    WorkspaceRole? Role,
    bool AiEnabled,
    ChapterStatus ChapterStatus,
    bool HasBible,
    int ScriptLineCount,
    int DialogueLineCount,
    Guid? LatestLayoutRevisionId,
    int LayoutPanelsAlive,
    int ChapterPageCount,
    AssignmentGate Assignment,
    string? ScriptLockReason,
    int LinkedLineCount,
    bool SeriesAiEnabled = true)
{
    public const string SeriesAiOffMessage = "Producer đã tắt AI cho Series này.";

    private static readonly StageTaskStatus[] GridWorkingStatuses = [StageTaskStatus.InProgress, StageTaskStatus.ReworkRequired];

    public static async Task<AiWorkflowFacts> LoadAsync(
        IPanelForgeDbContext db, IWorkspaceAuthorizationService auth, Guid userId, Guid workspaceId,
        Chapter chapter, CancellationToken ct)
    {
        var role = await auth.GetSeriesMemberRoleAsync(userId, chapter.SeriesId, ct); // spec D10: vai trò theo Series
        var aiEnabled = await db.WorkspaceAiConfigs.AsNoTracking().AnyAsync(c => c.WorkspaceId == workspaceId, ct);
        var seriesAiEnabled = await db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId).Select(s => s.AiEnabled).FirstOrDefaultAsync(ct);
        var hasBible = await db.SeriesBibles.AsNoTracking().AnyAsync(b => b.SeriesId == chapter.SeriesId, ct);

        var lines = await db.ScriptLines.AsNoTracking().CountAsync(l => l.ChapterId == chapter.Id, ct);
        var dialogue = await db.ScriptLines.AsNoTracking().CountAsync(
            l => l.ChapterId == chapter.Id && l.DialogueText != null && l.DialogueText != "", ct);
        var linked = await db.ScriptLines.AsNoTracking().CountAsync(l => l.ChapterId == chapter.Id && l.PanelId != null, ct);
        var pages = await db.Pages.AsNoTracking().CountAsync(p => p.ChapterId == chapter.Id, ct);
        var alive = 0;
        Guid? layoutRevisionId = null;
        var layout = await LatestLayoutAsync(db, chapter.Id, ct);
        if (layout is not null)
        {
            layoutRevisionId = layout.Id;
            var panelIds = AiLayoutMapping.Read(layout.MappingJson).Select(p => p.PanelId).ToList();
            alive = await db.Panels.AsNoTracking().CountAsync(p => panelIds.Contains(p.Id), ct);
        }

        var gate = role is null or WorkspaceRole.Producer
            ? AssignmentGate.Open
            : await EvaluateAssignmentAsync(db, userId, chapter, role.Value, ct);

        return new AiWorkflowFacts(workspaceId, role, aiEnabled, chapter.Status, hasBible, lines, dialogue,
            layoutRevisionId, alive, pages, gate, chapter.ScriptLockReason, linked, seriesAiEnabled);
    }

    public static Task<ContentRevision?> LatestLayoutAsync(IPanelForgeDbContext db, Guid chapterId, CancellationToken ct) =>
        db.ContentRevisions.AsNoTracking()
            .Where(r => r.ChapterId == chapterId && r.Kind == ContentRevisionKind.Layout)
            .OrderByDescending(r => r.VersionNumber).FirstOrDefaultAsync(ct);

    /// <summary>
    /// Chương đã có lưới thì xét theo ô (xem EvaluateGridAssignmentAsync). Chương chưa có lưới (trước Gate 1) → việc mở cho mọi
    /// thành viên cùng vai trò.
    /// </summary>
    internal static async Task<AssignmentGate> EvaluateAssignmentAsync(
        IPanelForgeDbContext db, Guid userId, Chapter chapter, WorkspaceRole role, CancellationToken ct)
    {
        if (await WorkScopeGuard.UsesGridAsync(db, chapter.Id, ct))
            return await EvaluateGridAssignmentAsync(db, userId, chapter.Id, role, ct);

        return AssignmentGate.Open;
    }

    /// <summary>
    /// Chương dùng lưới: giống <see cref="WorkScopeGuard"/>. Artist/Letterer phải giữ ô đang làm, đầu vào còn hiệu lực.
    /// Writer/Editor chỉ cần là người được giao; chưa giao lô nào cho hai vai trò này thì việc vẫn mở.
    /// </summary>
    private static async Task<AssignmentGate> EvaluateGridAssignmentAsync(
        IPanelForgeDbContext db, Guid userId, Guid chapterId, WorkspaceRole role, CancellationToken ct)
    {
        var cells = await (from t in db.StageTasks.AsNoTracking()
                           join l in db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
                           where t.ChapterId == chapterId && l.AssignedRole == role && t.Status != StageTaskStatus.Cancelled
                           select new { t.Status, t.IsInputOutdated, l.AssigneeUserId }).ToListAsync(ct);
        var needsHeldCell = role is WorkspaceRole.Artist or WorkspaceRole.Letterer;
        if (cells.Count == 0)
            return needsHeldCell
                ? new AssignmentGate(true, $"Chương dùng lưới giao việc nhưng chưa có ô nào giao cho vai trò {role}.")
                : AssignmentGate.Open;

        var mine = cells.Where(c => c.AssigneeUserId == userId).ToList();
        if (mine.Count == 0)
            return new AssignmentGate(true, $"Chapter đã giao việc vai trò {role} cho thành viên khác trên lưới giao việc.");
        if (!needsHeldCell || mine.Any(c => GridWorkingStatuses.Contains(c.Status) && !c.IsInputOutdated))
            return new AssignmentGate(true, null);
        return new AssignmentGate(true, mine.Any(c => c.IsInputOutdated)
            ? "Đầu vào của ô việc đã lỗi thời, chờ Producer xử lý Impact Review."
            : "Bạn chưa có ô việc nào đang làm trên lưới giao việc.");
    }

    /// <summary>Danh sách điều kiện còn thiếu cho một loại workflow; rỗng = chạy được. Thứ tự: quyền → cấu hình → trạng thái → context.</summary>
    public IReadOnlyList<AiMissingConditionDto> Evaluate(AiWorkflowType type, bool appendScript = false)
    {
        var missing = new List<AiMissingConditionDto>();
        void Add(string code, string kind, string message) => missing.Add(new AiMissingConditionDto(code, kind, message));

        var allowed = AiWorkflowPolicy.RunRoles(type);
        if (Role is null)
        {
            Add("NOT_MEMBER", "Permission", "Bạn không phải thành viên của Workspace này.");
            return missing;
        }
        if (!allowed.Contains(Role.Value))
            Add("ROLE_NOT_ALLOWED", "Permission",
                $"Vai trò {Role} không được chạy nhiệm vụ này (cần: {string.Join("/", allowed)}).");
        else if (Assignment.BlockedReason is not null)
            Add("ASSIGNMENT_REQUIRED", "Permission", Assignment.BlockedReason);

        if (!AiEnabled) Add("AI_DISABLED", "Config", "Studio chưa có cấu hình AI.");
        else if (!SeriesAiEnabled) Add("AI_DISABLED", "Config", SeriesAiOffMessage);

        if (AiWorkflowPolicy.ProducesApplicableSuggestions(type) && ChapterStatus is not (ChapterStatus.PreProduction or ChapterStatus.InProduction))
            Add("CHAPTER_LOCKED", "State", $"Chapter đang ở trạng thái {ChapterStatus} (chỉ đọc), không thể tạo đề xuất áp dụng được.");

        // Script và Layout đều đổi dòng hoặc neo dòng của kịch bản nên dừng khi Frozen, trước khi tốn token
        if (ScriptLockReason is not null && type is AiWorkflowType.Script or AiWorkflowType.FullScene or AiWorkflowType.Storyboard)
            Add("SCRIPT_FROZEN", "State", ScriptLockReason);

        if (!HasBible) Add("NO_BIBLE", "Context", "Series chưa có Series Bible.");

        switch (type)
        {
            case AiWorkflowType.Script or AiWorkflowType.FullScene:
                // Viết nối chỉ thêm dòng mới nên không đụng liên kết Panel của dòng cũ
                if (LinkedLineCount > 0 && !(appendScript && type == AiWorkflowType.Script))
                    Add("SCRIPT_LINES_LINKED", "State", "Kịch bản có dòng đã gắn Panel; thay cả script bằng AI sẽ làm mất liên kết này.");
                break;
            case AiWorkflowType.Storyboard:
                if (ScriptLineCount == 0) Add("NO_SCRIPT", "Context", "Chương chưa có script. Chạy workflow Script và Accept trước.");
                if (ChapterPageCount > 0 || LinkedLineCount > 0)
                    Add("CHAPTER_HAS_PAGES", "State", "Chương đã có Page hoặc dòng đã gắn Panel; layout AI chỉ áp dụng vào chương chưa phân khung.");
                break;
            case AiWorkflowType.Editor:
                if (ScriptLineCount == 0) Add("NO_SCRIPT", "Context", "Chương chưa có script để review.");
                break;
            case AiWorkflowType.Artist:
                if (LatestLayoutRevisionId is null) Add("NO_LAYOUT", "Context", "Chương chưa có layout đã Accept. Chạy Storyboard và Accept layout trước.");
                else if (LayoutPanelsAlive == 0) Add("NO_PANELS", "Context", "Các Panel của layout đã Accept không còn tồn tại.");
                break;
        }
        return missing;
    }
}
