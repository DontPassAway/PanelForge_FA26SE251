using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Workflow;

/// <summary>
/// Đại diện cho một bước/giai đoạn trong quy trình sản xuất (Script, Thumbnail, Pencil, Ink, Color, Letter, Review, Approved).
/// </summary>
public class PipelineStage : BaseEntity
{
    public Guid PipelineDefinitionId { get; private set; }
    public string Name { get; private set; } = default!;
    public string Slug { get; private set; } = default!;
    public int StageOrder { get; private set; }
    public string? ColorCode { get; private set; }
    public WorkspaceRole? AllowedRole { get; private set; }
    public bool IsApprovalGate { get; private set; }
    public bool IsInitial { get; private set; }
    public bool IsTerminal { get; private set; }
    public bool IsEnabled { get; private set; } = true;
    public int? EstimatedDurationDays { get; private set; }
    /// <summary>Công cụ AI sinh ảnh gắn cho bước này (None = chỉ ảnh tham khảo).</summary>
    public AiImageTool AiImageTool { get; private set; }
    /// <summary>Điểm ảnh của bước này đi vào bản cuối (Ink, Color...): ảnh AI ở bước này bật cờ AI của trang.</summary>
    public bool AiPixelsInFinal { get; private set; }

    /// <summary>
    /// Vai trò Workspace được giữ việc của stage có <paramref name="allowedRole"/>.
    /// BR-31: Lettering mặc định do Artist của trang làm; Letterer chỉ là phụ việc tuỳ chọn,
    /// nên stage dành cho Letterer cũng nhận Artist. Stage dành cho Editor (duyệt cả chương) cũng nhận Producer:
    /// Producer giao cho Editor hoặc tự duyệt (quyết định 2026-12-10).
    /// </summary>
    public static IReadOnlyList<WorkspaceRole> RolesAllowedFor(WorkspaceRole allowedRole) => allowedRole switch
    {
        WorkspaceRole.Letterer => [WorkspaceRole.Letterer, WorkspaceRole.Artist],
        WorkspaceRole.Editor => [WorkspaceRole.Editor, WorkspaceRole.Producer],
        _ => [allowedRole]
    };

    /// <summary>Người có vai trò <paramref name="role"/> có được giữ việc của stage này không (BR-31).</summary>
    public bool CanBeHeldBy(WorkspaceRole role) =>
        AllowedRole is not { } allowed || RolesAllowedFor(allowed).Contains(role);

    /// <summary>
    /// Nhánh chạy song song (BR-19), vd "A" = Ink → Color, "B" = Lettering. null = bước chung, chờ mọi nhánh trước nó.
    /// Xem <see cref="StageDependencies"/>.
    /// </summary>
    public string? Track { get; private set; }
    public const int MaxTrackLength = 20;

    /// <summary>Giao việc hàng loạt: Chapter = 1 việc cả chương (Script/Review), Page = mỗi trang 1 việc (Pencil/Ink/Color/Letter).</summary>
    public WorkflowEntityType AssignmentGranularity { get; private set; } = WorkflowEntityType.Chapter;

    public PipelineDefinition PipelineDefinition { get; private set; } = default!;
    public ICollection<StageTransition> OutgoingTransitions { get; private set; } = [];
    public ICollection<StageTransition> IncomingTransitions { get; private set; } = [];

    private PipelineStage() { }

    /// <summary>
    /// Quyết định 2026-11-29 + BR-34: Pencil luôn là cổng Editor duyệt theo trang. Ink/Letter và bản dịch
    /// đều mở sau khi Pencil được duyệt, nên lệnh thêm/sửa công đoạn của Producer không cho tắt cổng này.
    /// </summary>
    public static bool IsPencilSlug(string? slug) =>
        string.Equals(slug?.Trim(), "pencil", StringComparison.OrdinalIgnoreCase);

    public static PipelineStage Create(
        Guid pipelineDefinitionId,
        string name,
        string slug,
        int stageOrder,
        string? colorCode = null,
        WorkspaceRole? allowedRole = null,
        bool isApprovalGate = false,
        bool isInitial = false,
        bool isTerminal = false,
        int? estimatedDurationDays = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ValidateLengths(name, colorCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stageOrder);

        return new PipelineStage
        {
            PipelineDefinitionId = pipelineDefinitionId,
            Name = name.Trim(),
            Slug = slug.Trim().ToLowerInvariant(),
            StageOrder = stageOrder,
            ColorCode = colorCode?.Trim(),
            AllowedRole = allowedRole,
            IsApprovalGate = isApprovalGate,
            IsInitial = isInitial,
            IsTerminal = isTerminal,
            EstimatedDurationDays = estimatedDurationDays,
            AssignmentGranularity = allowedRole is WorkspaceRole.Artist or WorkspaceRole.Letterer
                ? WorkflowEntityType.Page : WorkflowEntityType.Chapter
        };
    }

    public void UpdateDetails(
        string name,
        string? colorCode,
        WorkspaceRole? allowedRole,
        bool isApprovalGate,
        int? estimatedDurationDays)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ValidateLengths(name, colorCode);
        Name = name.Trim();
        ColorCode = colorCode?.Trim();
        AllowedRole = allowedRole;
        IsApprovalGate = isApprovalGate;
        EstimatedDurationDays = estimatedDurationDays;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Producer tắt stage không dùng cho Series (vd. Color với truyện trắng đen, phiếu V1.2: Color là phạm vi mở rộng)
    /// thay vì xoá, vì stage đã có dữ liệu thì không xoá được. BR-19 bỏ qua stage tắt khi tìm stage trước.
    /// </summary>
    public void SetEnabled(bool isEnabled)
    {
        if (IsEnabled == isEnabled) return;
        if (!isEnabled && (IsInitial || IsTerminal))
            throw new InvalidOperationException("Không thể tắt stage đầu hoặc stage cuối của pipeline.");
        IsEnabled = isEnabled;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Producer gắn công cụ AI và cờ "điểm ảnh vào bản cuối"; luật cả chuỗi do handler kiểm (AiImageStageRules).</summary>
    public void SetAiImage(AiImageTool tool, bool pixelsInFinal)
    {
        if (!Enum.IsDefined(tool)) throw new ArgumentException($"Công cụ AI '{tool}' không hợp lệ.");
        if (AiImageTool == tool && AiPixelsInFinal == pixelsInFinal) return;
        AiImageTool = tool;
        AiPixelsInFinal = pixelsInFinal;
        UpdatedAt = DateTime.UtcNow;
    }

    public void SetTrack(string? track)
    {
        var normalized = string.IsNullOrWhiteSpace(track) ? null : track.Trim().ToUpperInvariant();
        if (normalized?.Length > MaxTrackLength)
            throw new ArgumentException($"Tên nhánh tối đa {MaxTrackLength} ký tự.");
        if (Track == normalized) return;
        Track = normalized;
        UpdatedAt = DateTime.UtcNow;
    }

    // Khớp schema: name varchar(100), color_code varchar(20)
    private static void ValidateLengths(string name, string? colorCode)
    {
        if (name.Trim().Length > 100)
            throw new ArgumentException("Tên stage tối đa 100 ký tự.");
        if (colorCode?.Trim().Length > 20)
            throw new ArgumentException("Mã màu tối đa 20 ký tự.");
    }

    /// <summary>Chỉ PipelineDefinition được đổi vị trí / cờ biên để giữ thứ tự 1..n liên tục.</summary>
    internal void SetPosition(int stageOrder, bool isInitial, bool isTerminal)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stageOrder);
        if (StageOrder == stageOrder && IsInitial == isInitial && IsTerminal == isTerminal) return;

        StageOrder = stageOrder;
        IsInitial = isInitial;
        IsTerminal = isTerminal;
        UpdatedAt = DateTime.UtcNow;
    }
}
