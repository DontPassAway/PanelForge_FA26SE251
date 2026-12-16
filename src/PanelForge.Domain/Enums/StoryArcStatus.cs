namespace PanelForge.Domain.Enums;

/// <summary>Spec V3 §7.3: Planned → Active (A1, Gate 1) → Closed (A2) → Active (mở lại, A3).</summary>
public enum StoryArcStatus
{
    Planned,
    Active,
    Closed
}
