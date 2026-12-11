namespace PanelForge.Application.Common;

/// <summary>
/// Tính offset phân trang an toàn, tránh tràn số int khi client truyền page rất lớn (vd int.MaxValue).
/// </summary>
public static class PaginationGuard
{
    public static int SafeSkip(int page, int pageSize)
    {
        var safePage = Math.Max(1, page);
        var safeSize = Math.Max(1, pageSize);
        var offset = (long)(safePage - 1) * safeSize;
        return offset >= int.MaxValue ? int.MaxValue : (int)offset;
    }
}
