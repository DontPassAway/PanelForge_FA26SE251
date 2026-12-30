namespace PanelForge.Application.Features.AiAgents.Models;

/// <summary>
/// Cấu hình phía Backend cho tính năng AI Multi-Agent (section "AiService" trong appsettings / user-secrets).
/// ServiceKey là khoá dịch vụ giữa hai service — chỉ đặt qua user-secrets, không đưa vào appsettings.json.
/// </summary>
public sealed class AiAgentSettings
{
    public const string SectionName = "AiService";

    public string GeminiModel { get; set; } = "gemini-3.8-flash";
    public string ServiceUrl { get; set; } = "http://127.0.0.1:5055";
    public string? ServiceKey { get; set; }
    public int MaxRevisionRounds { get; set; } = 2;
    /// <summary>Run Queued/Running không có hoạt động quá thời gian này sẽ bị đánh dấu Interrupted.</summary>
    public int RunStaleAfterSeconds { get; set; } = 300;
    public int ServiceTimeoutSeconds { get; set; } = 10;
    /// <summary>Copilot sync: timeout một lần gọi và số lượt tối đa mỗi phút cho MỘT Series.</summary>
    public int CopilotTimeoutSeconds { get; set; } = 30;
    public int CopilotCallsPerMinutePerSeries { get; set; } = 10;
    /// <summary>OPS-03: số token giữ chỗ trước mỗi lượt Copilot, chốt lại theo số thật sau khi gọi.</summary>
    public long CopilotReservedTokens { get; set; } = 4000;
    /// <summary>OPS-03: token giữ chỗ khi bắt đầu một workflow nhiều agent; bước đầu có token sẽ chốt về số thật.</summary>
    public long WorkflowReservedTokens { get; set; } = 20000;
    /// <summary>TASK-524: token giữ chỗ cho một lần Vision đọc ảnh (so ảnh, rút Visual DNA); thực tế khoảng 1.700-3.600.</summary>
    public long VisionReservedTokens { get; set; } = 5000;

    /// <summary>
    /// Sinh ảnh mặc định: Gemini (dùng key Workspace, hỗ trợ nhiều ảnh tham chiếu).
    /// Lưu ý cho admin: model dự phòng gemini-3.1-flash-lite-image yếu khi có nhiều ảnh tham chiếu hoặc sửa nhiều lượt.
    /// </summary>
    public string ImageProvider { get; set; } = "Gemini";
    public string GeminiImageModel { get; set; } = "gemini-nano-banana-2.1";
    public int ImageTimeoutSeconds { get; set; } = 100;
    /// <summary>
    /// Phong cách chèn trước prompt ảnh khi prompt chưa nói tới manga/comic (prompt đã duyệt từ trước, model ảnh mặc định ra ảnh chụp).
    /// Để trống để tắt. Style rules của Series vẫn nằm trong prompt do Artist Agent soạn.
    /// </summary>
    public string ThumbnailStylePrefix { get; set; } =
        "Manga comic panel, black-and-white ink line art, screentone shading, expressive anime-style faces, dynamic comic composition, hand-drawn illustration, not a photograph.";
    /// <summary>Số job sinh ảnh chạy đồng thời tối đa cho MỘT Series.</summary>
    public int ImageJobsPerSeries { get; set; } = 2;
    /// <summary>
    /// Giá MỘT ảnh AI (USD) để ước tính trong báo cáo. Null = chưa có giá: báo cáo ghi "chưa có giá", không đoán (TASK-526).
    /// Chỉ đặt khi mọi model ảnh đang dùng cùng một giá.
    /// </summary>
    public decimal? ImageCostUsd { get; set; }
    /// <summary>
    /// Số ngày giữ file ảnh của nháp AI đã bỏ / lỗi trước khi worker nền xoá file (TASK-425.23). Bản ghi nháp (truy vết) luôn giữ.
    /// 0 hoặc âm = không dọn.
    /// </summary>
    public int ImageDraftRetentionDays { get; set; } = 30;

    /// <summary>
    /// Công cụ AI sinh ảnh đang tắt toàn hệ thống (TASK-425.21): công cụ không đạt ngưỡng Đợt 0 (KE_HOACH mục 16) đặt vào đây,
    /// vd <c>"DisabledImageTools": ["FlatColor"]</c>. Tắt thì không tạo nháp mới, Producer không gắn được vào bước, Series mới không
    /// gắn mặc định. Tắt TextToImage chặn cả ảnh tham khảo. Mặc định rỗng: không tắt gì.
    /// </summary>
    public List<PanelForge.Domain.Enums.AiImageTool> DisabledImageTools { get; set; } = [];

    /// <summary>TASK-453: nháp bị Vision đánh lệch thì tự vẽ lại một lượt (tốn thêm một ảnh AI). false = chỉ gắn cảnh báo.</summary>
    public bool AutoFixImageDrafts { get; set; } = true;

    public bool IsImageToolEnabled(PanelForge.Domain.Enums.AiImageTool tool) => !DisabledImageTools.Contains(tool);

    /// <summary>Chế độ demo: hiện workflow FullScene (Script → Storyboard → Editor trong một lần chạy) trong danh sách nhiệm vụ.
    /// Tắt mặc định; FullScene vẫn chạy được qua API khi gọi trực tiếp.</summary>
    public bool ShowFullSceneWorkflow { get; set; }

}