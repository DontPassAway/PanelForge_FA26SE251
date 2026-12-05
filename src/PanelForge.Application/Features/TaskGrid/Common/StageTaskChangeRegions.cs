using System.Text.Json;
using PanelForge.Application.Features.TaskGrid.Models;

namespace PanelForge.Application.Features.TaskGrid.Common;

/// <summary>Vùng khoanh của một mục sửa lưu vào ChangeRequest.RegionJson; dùng chung cho trả sửa và mở lại ô.</summary>
internal static class StageTaskChangeRegions
{
    public static string? ToJson(StageTaskChangeItemRequest item) => item.Region is { } r
        ? JsonSerializer.Serialize(new { x = r.X, y = r.Y, w = r.W, h = r.H })
        : string.IsNullOrWhiteSpace(item.RegionJson) ? null : item.RegionJson;
}
