namespace PanelForge.Domain.Enums;

/// <summary>Spec V3 §7.4: loại tuyến truyện.</summary>
public enum PlotThreadKind
{
    Foreshadowing,
    Mystery,
    Promise,
    Subplot,
    Relationship
}

/// <summary>Spec V3 §7.3: Open → Resolved (có P) | Abandoned (có lý do); Resolved → Open khi rút P hoặc mở lại.</summary>
public enum PlotThreadStatus
{
    Open,
    Resolved,
    Abandoned
}

/// <summary>Spec V3 §7.4: S, H, E, P, R.</summary>
public enum PlotBeatKind
{
    Setup,
    Hint,
    Escalate,
    Payoff,
    RedHerring
}
