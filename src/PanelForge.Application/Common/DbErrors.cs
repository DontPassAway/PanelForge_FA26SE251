using Microsoft.EntityFrameworkCore;

namespace PanelForge.Application.Common;

/// <summary>
/// ART-17: nhận biết lỗi trùng khoá unique của PostgreSQL (SQLSTATE 23505) mà không phụ thuộc Npgsql ở tầng Application.
/// Dùng cho các chỗ tính số phiên bản <c>max + 1</c>: người thua cuộc đua nhận 409 thay vì 500.
/// </summary>
public static class DbErrors
{
    private const string UniqueViolation = "23505";

    public static bool IsUniqueViolation(DbUpdateException ex, string? indexName = null)
    {
        for (Exception? inner = ex.InnerException; inner != null; inner = inner.InnerException)
        {
            var type = inner.GetType();
            if (type.GetProperty("SqlState")?.GetValue(inner) as string != UniqueViolation)
                continue;
            if (indexName is null)
                return true;
            var constraint = type.GetProperty("ConstraintName")?.GetValue(inner) as string;
            return string.Equals(constraint, indexName, StringComparison.OrdinalIgnoreCase)
                   || inner.Message.Contains(indexName, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}
