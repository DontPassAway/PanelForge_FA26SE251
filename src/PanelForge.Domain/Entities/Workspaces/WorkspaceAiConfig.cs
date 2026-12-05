using PanelForge.Domain.Common;

using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Workspaces;

/// <summary>
/// Cấu hình AI Provider và hạn mức Token theo Workspace (UC-02, A-01, NFR-03).
/// </summary>
public class WorkspaceAiConfig : BaseEntity
{
    public Guid WorkspaceId { get; private set; }
    /// <summary>xmin: hai lần giữ chỗ/ghi token cùng lúc không ghi đè nhau (OPS-03).</summary>
    public uint RowVersion { get; private set; }
    public string Provider { get; private set; } = "Google Gemini";
    public string? ApiKeyEncrypted { get; private set; }
    /// <summary>API do Admin khai báo trong bảng ai_provider_credentials. Có giá trị thì thay cho Provider/ApiKeyEncrypted ở trên.</summary>
    public Guid? ProviderCredentialId { get; private set; }
    /// <summary>API riêng cho sinh ảnh (dùng ImageModel của credential đó). null = sinh ảnh theo API chữ/cấu hình hệ thống như trước.</summary>
    public Guid? ImageProviderCredentialId { get; private set; }
    public bool IsEnabled { get; private set; } = true;
    public long MonthlyTokenQuota { get; private set; } = 1_000_000;
    public long UsedTokensCurrentMonth { get; private set; } = 0;

    /// <summary>
    /// D12: Studio dùng token chia từ kho Producer đã mua một lần. Khi true, <see cref="MonthlyTokenQuota"/> là tổng
    /// token được chia (không theo tháng) và <see cref="UsedTokensCurrentMonth"/> là tổng đã dùng, không reset đầu tháng.
    /// </summary>
    public bool IsPrepaidTokenBudget { get; private set; }

    /// <summary>V1.2: quota ảnh sinh ra mỗi tháng, cùng bộ giới hạn và cùng chu kỳ reset với token. 0 = không giới hạn (giống token).</summary>
    public long MonthlyImageQuota { get; private set; } = 0;
    public long UsedImagesCurrentMonth { get; private set; } = 0;
    /// <summary>Quota ảnh theo ngày UTC (0 = không giới hạn): chặn một ngày dùng hết quota tháng.</summary>
    public long DailyImageQuota { get; private set; } = 0;
    /// <summary>Số ảnh đã sinh trong ngày <see cref="ImageDay"/>; sang ngày khác coi như 0.</summary>
    public long UsedImagesToday { get; private set; } = 0;
    public DateTime? ImageDay { get; private set; }

    /// <summary>Số lượt gọi AI tối đa mỗi tháng (cùng chu kỳ reset với token). 0 = không giới hạn.</summary>
    public long MonthlyRequestQuota { get; private set; } = 0;
    public long? MonthlyTranslationCharacterQuota { get; private set; }
    public long? MonthlyTranslationTokenQuota { get; private set; }

    public void SetTranslationQuota(QuotaResourceType meter, long quota)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(quota);
        switch (meter)
        {
            case QuotaResourceType.TranslationCharacters: MonthlyTranslationCharacterQuota = quota; break;
            case QuotaResourceType.TranslationTokens: MonthlyTranslationTokenQuota = quota; break;
            default: throw new ArgumentOutOfRangeException(nameof(meter));
        }
    }
    public long UsedRequestsCurrentMonth { get; private set; } = 0;
    /// <summary>Số lượt gọi AI tối đa trong một phút (cửa sổ cố định 60 giây). 0 = không giới hạn.</summary>
    public int RequestsPerMinuteLimit { get; private set; } = 0;
    public DateTime? RateWindowStartedAt { get; private set; }
    public int RequestsInRateWindow { get; private set; } = 0;

    public static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);
    /// <summary>
    /// Model mặc định phải gồm model văn bản và ảnh mà AI service đang chạy, nếu không mọi lượt chạy bị chặn.
    /// Dòng 3.x đứng đầu: key của project Google mới bị từ chối dòng 2.5 ("no longer available to new users");
    /// giữ 2.5 cho key cũ vẫn còn quyền dùng.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultAllowedModels =
        ["gemini-3.8-flash", "gemini-3.1-pro-preview", "gemini-2.5-flash", "gemini-2.5-pro", "gemini-2.5-flash-image"];
    public const string DefaultAllowedModelsJson =
        "[\"gemini-3.8-flash\",\"gemini-3.1-pro-preview\",\"gemini-2.5-flash\",\"gemini-2.5-pro\",\"gemini-2.5-flash-image\"]";

    public string AllowedModelsJson { get; private set; } = DefaultAllowedModelsJson;
    /// <summary>
    /// Từ cấm phía mình cho prompt sinh ảnh (TASK-425.32, KE_HOACH mục 11, 14): tên hoạ sĩ... do Producer đặt. Kiểm ở yêu cầu thêm và
    /// prompt sửa tay trước khi xếp hàng gọi nhà cung cấp; là hàng rào tối thiểu, kèm cam kết sử dụng của Studio.
    /// </summary>
    public List<string> ImageBlockedTerms { get; private set; } = [];
    public DateTime? LastResetAt { get; private set; }

    public StudioWorkspace Workspace { get; private set; } = default!;

    private WorkspaceAiConfig() { }

    public static WorkspaceAiConfig Create(
        Guid workspaceId,
        string provider = "Google Gemini",
        string? apiKey = null,
        long monthlyTokenQuota = 1_000_000,
        string? allowedModelsJson = null)
    {
        return new WorkspaceAiConfig
        {
            WorkspaceId = workspaceId,
            Provider = string.IsNullOrWhiteSpace(provider) ? "Google Gemini" : provider.Trim(),
            ApiKeyEncrypted = apiKey?.Trim(),
            IsEnabled = true,
            MonthlyTokenQuota = Math.Max(0, monthlyTokenQuota),
            UsedTokensCurrentMonth = 0,
            AllowedModelsJson = string.IsNullOrWhiteSpace(allowedModelsJson)
                ? DefaultAllowedModelsJson
                : allowedModelsJson.Trim(),
            LastResetAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
    }

    public void UpdateSettings(
        string provider,
        string? apiKey,
        bool isEnabled,
        long monthlyTokenQuota,
        string allowedModelsJson)
    {
        Provider = string.IsNullOrWhiteSpace(provider) ? Provider : provider.Trim();
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            ApiKeyEncrypted = apiKey.Trim();
        }
        IsEnabled = isEnabled;
        MonthlyTokenQuota = Math.Max(0, monthlyTokenQuota);
        if (!string.IsNullOrWhiteSpace(allowedModelsJson))
        {
            AllowedModelsJson = allowedModelsJson.Trim();
        }
        UpdatedAt = DateTime.UtcNow;
    }

    public void SetImageBlockedTerms(IEnumerable<string> terms)
    {
        ImageBlockedTerms = terms.Select(t => t.Trim()).Where(t => t.Length > 0)
            .DistinctBy(t => t.ToLowerInvariant()).ToList();
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>null = chưa chọn API (TASK-350: không còn key riêng theo Studio).</summary>
    public void UseProviderCredential(Guid? credentialId)
    {
        ProviderCredentialId = credentialId;
        UpdatedAt = DateTime.UtcNow;
    }

    public void UseImageProviderCredential(Guid? credentialId)
    {
        ImageProviderCredentialId = credentialId;
        UpdatedAt = DateTime.UtcNow;
    }

    public void RecordUsage(long tokensUsed)
    {
        if (tokensUsed > 0)
        {
            UsedTokensCurrentMonth += tokensUsed;
            UpdatedAt = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// OPS-03: giữ chỗ token ước lượng TRƯỚC khi gọi AI, để các yêu cầu chạy cùng lúc không cùng lọt qua ngưỡng.
    /// Phần giữ chỗ được trả lại/chốt bằng <see cref="SettleReservedTokens"/> khi biết số token thật.
    /// </summary>
    public bool TryReserveTokens(long tokens)
    {
        if (!HasTokensFor(tokens)) return false;
        if (tokens <= 0) return true;
        UsedTokensCurrentMonth += tokens;
        UpdatedAt = DateTime.UtcNow;
        return true;
    }

    private bool HasTokensFor(long tokens)
        => HasQuotaRemaining() && (tokens <= 0 || MonthlyTokenQuota <= 0 || UsedTokensCurrentMonth + tokens <= MonthlyTokenQuota);

    /// <summary>
    /// Mở một lượt gọi AI: kiểm token, lượt/tháng và lượt/phút rồi mới ghi cả ba cùng lúc, nên lượt bị từ chối
    /// không tốn gì. Gọi trong cùng lần lưu có khoá xmin để hai lượt song song không cùng lọt ngưỡng.
    /// </summary>
    public AiRequestDecision TryStartRequest(long reserveTokens, DateTime utcNow)
    {
        if (!HasTokensFor(reserveTokens)) return AiRequestDecision.TokenQuotaExceeded;
        if (MonthlyRequestQuota > 0 && UsedRequestsCurrentMonth >= MonthlyRequestQuota)
            return AiRequestDecision.MonthlyRequestQuotaExceeded;

        var windowOpen = RateWindowStartedAt is { } start && utcNow - start < RateWindow && utcNow >= start;
        if (RequestsPerMinuteLimit > 0 && windowOpen && RequestsInRateWindow >= RequestsPerMinuteLimit)
            return AiRequestDecision.RateLimited;

        if (!windowOpen)
        {
            RateWindowStartedAt = utcNow;
            RequestsInRateWindow = 0;
        }
        RequestsInRateWindow++;
        UsedRequestsCurrentMonth++;
        if (reserveTokens > 0) UsedTokensCurrentMonth += reserveTokens;
        UpdatedAt = utcNow;
        return AiRequestDecision.Accepted;
    }

    /// <summary>Giây còn lại tới khi cửa sổ lượt/phút đang mở kết thúc (để báo "thử lại sau").</summary>
    public int SecondsUntilRateWindowResets(DateTime utcNow)
        => RateWindowStartedAt is { } start
            ? Math.Max(1, (int)Math.Ceiling((start + RateWindow - utcNow).TotalSeconds))
            : 1;

    /// <summary>Admin đặt giới hạn lượt gọi AI (màn Tài nguyên). 0 = không giới hạn.</summary>
    public void SetRequestLimits(long? monthlyRequestQuota, int? requestsPerMinute)
    {
        if (monthlyRequestQuota is { } monthly)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(monthly);
            MonthlyRequestQuota = monthly;
        }
        if (requestsPerMinute is { } perMinute)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(perMinute);
            RequestsPerMinuteLimit = perMinute;
        }
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Chốt lần gọi đã giữ chỗ: trừ phần đã giữ, cộng số token thật (0 nếu gọi lỗi).</summary>
    public void SettleReservedTokens(long reserved, long actualUsed)
    {
        UsedTokensCurrentMonth = Math.Max(0, UsedTokensCurrentMonth - Math.Max(0, reserved) + Math.Max(0, actualUsed));
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Admin cấp lại token/tháng (OPS-21, OPS-23). 0 = không giới hạn.</summary>
    public void SetMonthlyTokenQuota(long quota)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(quota);
        MonthlyTokenQuota = quota;
        UpdatedAt = DateTime.UtcNow;
    }

    public void SetDailyImageQuota(long quota)
    {
        DailyImageQuota = Math.Max(0, quota);
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Số ảnh đã sinh trong ngày UTC của <paramref name="utcNow"/>.</summary>
    public long ImagesUsedOn(DateTime utcNow) => ImageDay == utcNow.Date ? UsedImagesToday : 0;

    /// <summary>Đã dùng từ 80% quota ảnh tháng hoặc ngày (quota 0 = không giới hạn thì không cảnh báo).</summary>
    public bool IsImageQuotaNearLimit(DateTime utcNow) =>
        NearLimit(UsedImagesCurrentMonth, MonthlyImageQuota) || NearLimit(ImagesUsedOn(utcNow), DailyImageQuota);

    private static bool NearLimit(long used, long quota) => quota > 0 && used * 5 >= quota * 4;

    public void SetMonthlyImageQuota(long quota)
    {
        MonthlyImageQuota = Math.Max(0, quota);
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Còn đủ quota để sinh thêm <paramref name="count"/> ảnh không (gọi TRƯỚC khi sinh, như HasQuotaRemaining với token).</summary>
    public bool HasImageQuotaFor(long count)
    {
        if (!IsEnabled) return false;
        if (DailyImageQuota > 0 && ImagesUsedOn(DateTime.UtcNow) + count > DailyImageQuota) return false;
        if (MonthlyImageQuota <= 0) return true; // unlimited
        return UsedImagesCurrentMonth + count <= MonthlyImageQuota;
    }

    /// <summary>Ghi nhận ảnh đã sinh thành công (gọi SAU khi sinh, như RecordUsage với token).</summary>
    public void RecordImages(long count)
    {
        if (count > 0)
        {
            var today = DateTime.UtcNow.Date;
            if (ImageDay != today) (ImageDay, UsedImagesToday) = (today, 0);
            UsedImagesToday += count;
            UsedImagesCurrentMonth += count;
            UpdatedAt = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Bộ đếm tháng chỉ được đưa về 0 khi có lượt gọi AI (OPS-22). Màn đọc mức dùng gọi hàm này để
    /// không hiện số của tháng trước khi Studio chưa gọi AI lần nào trong tháng mới (UTC).
    /// </summary>
    public static bool IsCountedThisMonth(DateTime? lastResetAt, DateTime createdAt, DateTime utcNow)
    {
        var last = lastResetAt ?? createdAt;
        return last.Year == utcNow.Year && last.Month == utcNow.Month;
    }

    /// <summary>D12: chuyển Studio sang token mua một lần (đặt khi chia tài nguyên từ kho Producer).</summary>
    public void UsePrepaidTokenBudget(long totalTokens)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(totalTokens);
        IsPrepaidTokenBudget = true;
        MonthlyTokenQuota = totalTokens;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Bộ đếm token có thuộc kỳ đang hiển thị không: token mua một lần luôn tính, token theo tháng chỉ khi cùng tháng.</summary>
    public static bool AreTokensCounted(bool isPrepaid, DateTime? lastResetAt, DateTime createdAt, DateTime utcNow)
        => isPrepaid || IsCountedThisMonth(lastResetAt, createdAt, utcNow);

    public void ResetMonthlyUsage()
    {
        // D12: token mua một lần dùng tới khi hết, không trả lại đầu tháng
        if (!IsPrepaidTokenBudget) UsedTokensCurrentMonth = 0;
        UsedImagesCurrentMonth = 0;
        UsedRequestsCurrentMonth = 0;
        LastResetAt = DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;
    }

    public bool HasQuotaRemaining()
    {
        if (!IsEnabled) return false;
        if (MonthlyTokenQuota <= 0) return true; // unlimited
        return UsedTokensCurrentMonth < MonthlyTokenQuota;
    }
}

public enum AiRequestDecision
{
    Accepted = 0,
    TokenQuotaExceeded = 1,
    MonthlyRequestQuotaExceeded = 2,
    RateLimited = 3
}
