using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Workspaces;

/// <summary>
/// Kho tài nguyên của một Producer (D12, 2026-11-28): Producer mua dung lượng lưu trữ và token AI bằng Ví (theo đơn giá Admin đặt).
/// Dung lượng chia cho từng Studio (<see cref="StudioWorkspace.StorageQuotaBytes"/>), tổng không vượt kho.
/// Token không chia (Kiên chốt 2026-12-09): mọi Studio của chủ kho dùng chung <see cref="Tokens"/>, đếm ở <see cref="UsedTokens"/>.
/// Producer chưa có kho (cấp quyền trước D12) giữ cách cũ: hạn mức Studio do Admin đặt.
/// </summary>
public class StudioResourcePool : BaseEntity
{
    /// <summary>xmin: hai lần chia tài nguyên cùng lúc chạm cùng kho → lần sau nhận 409, không cùng vượt kho.</summary>
    public uint RowVersion { get; private set; }

    public Guid OwnerId { get; private set; }
    public long StorageBytes { get; private set; }
    public long Tokens { get; private set; }

    /// <summary>Token các Studio của chủ kho đã dùng (kể cả phần đang giữ chỗ cho lượt đang chạy). Không reset theo tháng.</summary>
    public long UsedTokens { get; private set; }

    public long RemainingTokens => Math.Max(0, Tokens - UsedTokens);

    /// <summary>
    /// Số Studio chủ kho được tạo (OPS-43) = số lớn nhất trong các gói mở Studio đã mua/nhận.
    /// null = không giới hạn: kho có trước OPS-43 giữ cách cũ.
    /// </summary>
    public int? MaxStudios { get; private set; }

    private StudioResourcePool() { }

    public static StudioResourcePool Create(Guid ownerId, long storageBytes, long tokens)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(storageBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(tokens);
        return new StudioResourcePool { OwnerId = ownerId, StorageBytes = storageBytes, Tokens = tokens };
    }

    /// <summary>Mua gói / mua thêm: cộng dồn vào kho (chỉ cộng, không trừ, để không cắt phần Producer đã chia).</summary>
    public void Add(long storageBytes, long tokens)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(storageBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(tokens);
        StorageBytes += storageBytes;
        Tokens += tokens;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Mua/nhận gói mở Studio: lấy số Studio của gói cao nhất, không cộng dồn. Lần mua mở quyền tạo Studio
    /// đặt giới hạn đầu tiên; kho không giới hạn (có trước OPS-43) giữ nguyên.
    /// </summary>
    public void ApplyPlanStudioLimit(int maxStudios, bool opensStudio)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxStudios, 1);
        var next = MaxStudios switch
        {
            null when opensStudio => maxStudios,
            null => (int?)null,
            { } current => Math.Max(current, maxStudios),
        };
        if (next == MaxStudios) return;
        MaxStudios = next;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Còn đủ token cho lượt sắp chạy (giữ chỗ <paramref name="tokens"/>; 0 = chỉ cần kho chưa cạn).</summary>
    public bool HasTokensFor(long tokens) => tokens <= 0 ? UsedTokens < Tokens : UsedTokens + tokens <= Tokens;

    /// <summary>Giữ chỗ token trước khi gọi AI; cùng lần lưu với cấu hình Studio, xmin chặn hai lượt song song cùng lọt.</summary>
    public bool TryReserveTokens(long tokens)
    {
        if (!HasTokensFor(tokens)) return false;
        if (tokens > 0)
        {
            UsedTokens += tokens;
            UpdatedAt = DateTime.UtcNow;
        }
        return true;
    }

    /// <summary>Chốt lượt đã giữ chỗ: trả phần giữ, cộng token thật (0 nếu lượt lỗi). Gọi với reserved = 0 để chỉ cộng token đã dùng.</summary>
    public void SettleTokens(long reserved, long actualUsed)
    {
        UsedTokens = Math.Max(0, UsedTokens - Math.Max(0, reserved) + Math.Max(0, actualUsed));
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Đánh dấu kho đã đổi khi chia lại cho Studio, để xmin bắt hai lần chia song song.</summary>
    public void MarkAllocationChanged() => UpdatedAt = DateTime.UtcNow;
}
