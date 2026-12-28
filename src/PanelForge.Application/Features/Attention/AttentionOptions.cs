namespace PanelForge.Application.Features.Attention;

public sealed class AttentionOptions
{
    public bool Enabled { get; set; } = true;
    public int IntervalMinutes { get; set; } = 15;
    public int LeadHours { get; set; } = 24;
    public int RenotifyHours { get; set; } = 24;
    public int EscalationHours { get; set; } = 24;
    public int ReviewLockHours { get; set; } = 24;
    public int ReviewQueueHours { get; set; } = 48;
    public int PreProductionIdleDays { get; set; } = 7;
    public int ScriptPoolDays { get; set; } = 7;
}