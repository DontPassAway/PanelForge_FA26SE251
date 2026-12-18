using System.Security.Cryptography;
using System.Text;

namespace PanelForge.Application.Features.Payments.Common;

public static class SepayReference
{
    public static string FromId(long id) => FormattableString.Invariant($"sepay:{id}");

    public static Guid SubjectGuid(long id)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(FromId(id)));
        return new Guid(hash.AsSpan(0, 16));
    }
}
