namespace PanelForge.Application.Features.Payments.Common;

public static class SepayReference
{
    public static string FromId(long id) => FormattableString.Invariant($"sepay:{id}");
}
