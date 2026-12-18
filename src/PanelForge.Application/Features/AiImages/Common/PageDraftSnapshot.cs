using System.Text.Json;
using PanelForge.Application.Common;
using static PanelForge.Application.Features.AiImages.Common.AiImageDraftRules;

namespace PanelForge.Application.Features.AiImages.Common;

internal sealed record PageDraftSnapshot(PageGeometry Geometry, IReadOnlyList<SheetSource> Sheets)
{
    public string Write() => JsonSerializer.Serialize(this);

    public static Result<PageDraftSnapshot> Read(string? json)
    {
        try
        {
            if (json is not null && JsonSerializer.Deserialize<PageDraftSnapshot>(json) is
                { Geometry: { PageWidthPx: > 0, PageHeightPx: > 0, Canvas: { Width: > 0, Height: > 0 }, Slots.Count: > 0 }, Sheets: not null } snapshot
                && snapshot.Geometry.Slots.All(s => s is not null && s.PanelId != Guid.Empty && s.W > 0 && s.H > 0)
                && snapshot.Sheets.All(s => s is { RevisionId: not null, PanelNumbers.Count: > 0 }
                    && s.EntryId != Guid.Empty && s.RevisionId != Guid.Empty
                    && s.PanelNumbers.All(n => snapshot.Geometry.Slots.Any(p => p.ReadingOrder == n))))
                return Result<PageDraftSnapshot>.Success(snapshot);
        }
        catch (JsonException) { }
        return Result<PageDraftSnapshot>.Failure("Bản chụp khung hoặc tham chiếu của nháp bị hỏng. Hãy sinh lại.", ResultErrorCodes.Conflict);
    }
}
