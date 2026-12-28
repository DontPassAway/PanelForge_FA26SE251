namespace PanelForge.Domain.Enums;

/// <summary>SWS-D17: ngưỡng nhắc việc theo nhịp ra chương của Series.</summary>
public enum SlaPreset
{
    Weekly = 0,
    BiWeekly = 1,
    /// <summary>Mặc định: đúng ngưỡng nhắc hiện tại (<c>AttentionOptions</c>).</summary>
    Monthly = 2
}
