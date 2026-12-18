namespace PanelForge.Domain.Enums;

public enum AttentionKind { ChangeRequestDue, ChangeRequestOverdue, LotDue, LotOverdue, CellsStale, ThreadOverdue, PaymentUnmatched, WalletDrift }
public enum AttentionSeverity { Info, Warning, Critical }