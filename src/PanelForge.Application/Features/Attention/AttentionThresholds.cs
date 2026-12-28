using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

/// <summary>
/// SWS-D17: ngưỡng nhắc việc theo nhịp ra chương của Series. Nhắc trước hạn 24h, leo thang 24h và BR-40 vòng 3 không đổi theo preset.
/// </summary>
public sealed record AttentionThresholds(int ReviewLockHours, int ReviewQueueHours, int PreProductionIdleDays, int ScriptPoolDays)
{
    public static AttentionThresholds For(SlaPreset preset, AttentionOptions defaults) => preset switch
    {
        SlaPreset.Weekly => new(8, 12, 5, 5),
        SlaPreset.BiWeekly => new(16, 24, 7, 7),
        _ => new(defaults.ReviewLockHours, defaults.ReviewQueueHours, defaults.PreProductionIdleDays, defaults.ScriptPoolDays)
    };
}
