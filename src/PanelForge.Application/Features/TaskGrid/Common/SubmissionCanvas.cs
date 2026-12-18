using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;

namespace PanelForge.Application.Features.TaskGrid.Common;

internal sealed record ChangedCanvasPage(Guid PageId, int? PageNumber, long SubmittedVersion, long CurrentVersion);

internal static class SubmissionCanvas
{
    public const string ChangedMessage = "Canvas đã thay đổi kể từ khi nộp.";

    public static async Task<List<ChangedCanvasPage>> ChangedPagesAsync(IPanelForgeDbContext db, IPageRepository pages,
        StageTaskSubmission submission, CancellationToken ct)
    {
        var snapshot = JsonSerializer.Deserialize<Dictionary<Guid, long>>(submission.CanvasVersionsJson)!;
        var current = await pages.GetStreamVersionsAsync(snapshot.Keys, ct);
        var changed = snapshot.Where(kv => kv.Value != current[kv.Key]).ToList();
        if (changed.Count == 0) return [];

        var ids = changed.Select(kv => kv.Key).ToArray();
        var numbers = await db.Pages.IgnoreQueryFilters().AsNoTracking().Where(p => ids.Contains(p.Id) && p.ChapterId == submission.ChapterId)
            .ToDictionaryAsync(p => p.Id, p => (int?)p.PageNumber, ct);
        return changed.Select(kv => new ChangedCanvasPage(kv.Key, numbers.GetValueOrDefault(kv.Key), kv.Value, current[kv.Key]))
            .OrderBy(p => p.PageNumber).ThenBy(p => p.PageId).ToList();
    }
}
