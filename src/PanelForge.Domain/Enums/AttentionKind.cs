namespace PanelForge.Domain.Enums;

public enum AttentionKind { ChangeRequestDue, ChangeRequestOverdue, LotDue, LotOverdue, CellsStale, ThreadOverdue,
    ReviewLockHeld, ReviewQueueStale, ReleaseAtRisk, EditionDue, EditionOverdue, BibleDesignDue, PreProductionIdle,
    PaymentUnmatched, WalletDrift, OrphanWork, DownstreamSqueezed, DownstreamOverdue }
public enum AttentionSeverity { Info, Warning, Critical }