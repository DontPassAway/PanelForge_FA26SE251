using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Common;

internal sealed record ApprovedPriorPageInput(Guid? ReferenceId, IReadOnlyList<Guid> SourceReferenceIds, string? Reason);

/// <summary>
/// Luật dùng chung của nháp ảnh AI (KE_HOACH_AI_SINH_ANH mục 4, 7, 10, 11, 12): giới hạn hàng đợi, ghép prompt theo template
/// có phiên bản, đầu vào đã duyệt của bước trước cho công cụ biến đổi, ảnh tham chiếu theo đúng Bible revision đã chốt.
/// </summary>
internal static class AiImageDraftRules
{
    public const int MaxQueuedPerUser = 6, MaxQueuedPerSeries = 12;
    /// <summary>
    /// KE_HOACH mục 6, 13 (TASK-425.30): tối đa 3 nháp để nộp còn sống (chờ sinh hoặc chờ duyệt) mỗi panel ở mỗi bước; nháp chờ duyệt
    /// quá <see cref="StaleReadyDays"/> ngày thì worker tự bỏ. Ảnh tham khảo không tính.
    /// </summary>
    public const int MaxPendingPerPanel = 3, StaleReadyDays = 30;
    public const int MaxReferences = 5, MaxReferenceBytes = 4 * 1024 * 1024;
    private const int MaxSceneChars = 1500, MaxDescriptionChars = 400, MaxCharacters = 6;
    public const long EstimatedImageBytes = 2 * 1024 * 1024;
    public const string Feature = "AiImages.Draft";

    /// <summary>Tên + phiên bản template; đổi nội dung <see cref="BuildEditable"/> / <see cref="LockedConstraints"/> thì tăng số để truy vết được prompt cũ.</summary>
    public static string Template(AiImageTool tool, ImageMedium medium = ImageMedium.Sketch) => tool switch
    {
        AiImageTool.LineArt => "line-art@1",
        AiImageTool.FlatColor => "flat-color@1",
        _ => $"text-to-image@2-{medium.ToString().ToLowerInvariant()}"
    };

    /// <summary>
    /// Chất liệu ảnh "Tạo ảnh từ chữ" theo bước đang làm: Pencil ra phác chì, Ink ra nét mực, Color ra màu phẳng. Finished (màu
    /// hoàn chỉnh) chỉ cho ảnh tham khảo: đã bỏ qua mọi bước nên không bao giờ dùng/nộp được.
    /// </summary>
    public enum ImageMedium { Sketch, Ink, Flat, Finished }

    /// <summary>Chất liệu theo công cụ Producer gắn ở bước: Lên nét = nét mực, Tô phẳng = màu phẳng, còn lại (bước đầu) = phác chì.</summary>
    public static ImageMedium MediumOf(AiImageTool stageTool) => stageTool switch
    {
        AiImageTool.LineArt => ImageMedium.Ink,
        AiImageTool.FlatColor => ImageMedium.Flat,
        _ => ImageMedium.Sketch
    };

    /// <summary>Nháp "Ảnh hoàn chỉnh" nhận ra qua template (không thêm cột): sinh lại giữ nguyên chất liệu.</summary>
    public static bool IsFinished(string promptTemplate) =>
        promptTemplate.StartsWith(Template(AiImageTool.TextToImage, ImageMedium.Finished), StringComparison.Ordinal);

    /// <summary>
    /// Ảnh phải không màu (phác chì / nét mực): có màu ở đây là đã bỏ qua các bước sau. "text-to-image@1" (trước khi có chất liệu)
    /// là nháp bước đầu chuỗi vẽ nên cũng phải là phác.
    /// </summary>
    public static bool MustBeMonochrome(AiImageTool tool, string promptTemplate) => tool switch
    {
        AiImageTool.LineArt => true,
        AiImageTool.TextToImage => promptTemplate == AiPageContent.TemplateFor(tool)
                                   || promptTemplate.StartsWith("page-text-to-image@", StringComparison.Ordinal)
                                   || promptTemplate.StartsWith("patch-text-to-image@", StringComparison.Ordinal)
                                   || promptTemplate.StartsWith("text-to-image@1", StringComparison.Ordinal)
                                   || promptTemplate.StartsWith("text-to-image@2-sketch", StringComparison.Ordinal)
                                   || promptTemplate.StartsWith("text-to-image@2-ink", StringComparison.Ordinal),
        _ => false
    };

    public static bool MustBeMonochrome(AiImageDraftKind kind, AiImageTool tool, string promptTemplate) =>
        MustBeMonochrome(tool, promptTemplate)
        || (kind is AiImageDraftKind.Page or AiImageDraftKind.Patch && tool == AiImageTool.TextToImage);

    /// <summary>Tỉ lệ điểm ảnh có màu trên ngưỡng này = ảnh màu (giấy ngả vàng, nét ngả nâu của phác chì vẫn dưới ngưỡng).</summary>
    public const double MaxMonochromeColorFraction = 0.05;

    /// <summary>
    /// Tỉ lệ rộng/cao của khung panel để ảnh sinh ra đúng hình khung (không có thì Gemini ra ảnh vuông). Khung chưa đặt trên trang
    /// (không có diện tích) → null: để model tự chọn, không đoán theo khung mặc định.
    /// </summary>
    public static double? PanelAspectRatio(string boundingBox, int pageWidthPx, int pageHeightPx)
    {
        if (!PanelForge.Domain.Services.PanelOverlap.HasArea(boundingBox)) return null;
        var box = PanelForge.Application.Features.Chapters.Common.PanelBox.Parse(boundingBox, pageWidthPx, pageHeightPx);
        var ratio = box.Width / box.Height;
        return double.IsFinite(ratio) && ratio > 0 ? ratio : null;
    }

    public sealed record CharacterContext(Guid EntryId, string Name, string? Description, Guid? RevisionId,
        BibleEntryCategory Category = BibleEntryCategory.Character, string? VisualDna = null)
    {
        /// <summary>Visual DNA rút từ ảnh Concept (TASK-452), chưa có thì mô tả của Writer.</summary>
        public string? Appearance => string.IsNullOrWhiteSpace(VisualDna) ? Description : VisualDna;
    }

    /// <summary><c>Script</c>: dòng kịch bản của panel, chỉ có khi panel không có ImagePrompt của Artist Agent (Plan 19 §6.8).</summary>
    public sealed record SceneContext(string? Scene, IReadOnlyList<Guid> EntryIds, Guid? ImagePromptRevisionId, string? Script = null);

    /// <summary>
    /// Plan 19 §6.8: "Sinh lại" dùng ảnh nháp gốc làm tham chiếu. Đánh dấu bằng hậu tố template (như "+edited") để worker đọc ảnh
    /// của <c>ParentDraftId</c>, không cần cột mới.
    /// </summary>
    public const string ParentImageSuffix = "+parent";
    public const string ParentImageLine =
        "The reference image labeled 'previous version' is an earlier draft of this same panel: keep its composition, framing and characters, and change only what is requested.";
    public const string PreviousPanelLine =
        "The reference image labeled 'previous panel' is the approved panel right before this one in the same scene: keep characters, outfits, setting and lighting consistent with it, and show only what changes in this panel.";

    public static bool UsesParentImage(string promptTemplate) => promptTemplate.Contains(ParentImageSuffix, StringComparison.Ordinal);

    /// <summary>Gỡ dòng hướng dẫn panel liền trước cùng cảnh khi ảnh panel trước không thực sự được gửi đi (TASK-451).</summary>
    public static string WithoutPreviousPanelInstruction(string prompt)
    {
        if (!prompt.Contains(PreviousPanelLine, StringComparison.Ordinal)) return prompt;
        return string.Join('\n', prompt.Split('\n')
            .Where(line => !string.Equals(line.Trim(), PreviousPanelLine, StringComparison.Ordinal))
            .Select(line => line.TrimEnd('\r')));
    }

    public const int MaxEditedPromptChars = 3000;
    public const string LockedHeader = "Locked constraints (always apply, they override any request above):";

    /// <summary>
    /// Phần prompt người dùng xem/sửa được (TASK-425.15), theo thứ tự cố định (mục 11): phong cách → nhiệm vụ của công cụ → cảnh
    /// → ngoại hình từ Bible (bậc 2) → panel liền trước (bậc 8) → yêu cầu của người dùng.
    /// </summary>
    public static string BuildEditable(AiImageTool tool, bool backgroundOnly, string? stylePrefix, string? scene,
        IReadOnlyList<CharacterContext> characters, string? instruction, bool hasPreviousPanel, ImageMedium medium = ImageMedium.Sketch,
        string? script = null)
    {
        var sb = new StringBuilder();
        // Tiền tố phong cách cấu hình (mực đen trắng + screentone) chỉ hợp với công cụ biến đổi; "Tạo ảnh từ chữ" nói chất liệu riêng
        if (tool != AiImageTool.TextToImage && !string.IsNullOrWhiteSpace(stylePrefix)) sb.AppendLine(stylePrefix.Trim());
        var what = backgroundOnly ? "only the background / setting of this manga panel" : "this single manga panel";
        sb.AppendLine(tool switch
        {
            AiImageTool.LineArt => "Task: redraw the first reference image (a rough pencil sketch) as clean black-and-white manga line art. Keep the exact composition, poses and framing.",
            AiImageTool.FlatColor => "Task: add flat base colors to the first reference image (finished line art). Keep every line exactly as it is.",
            _ => medium switch
            {
                ImageMedium.Ink => $"Task: draw {what} as clean black-and-white manga ink line art (the Ink stage). Hand-drawn, not a photograph.",
                ImageMedium.Flat => $"Task: draw {what} as manga line art with flat base colors (the Color stage). Hand-drawn, not a photograph.",
                ImageMedium.Finished => $"Task: draw {what} as a finished full-color manga illustration (reference only). Hand-drawn, not a photograph.",
                _ => $"Task: draw {what} as a rough pencil sketch (the Pencil stage): loose grey graphite lines on white paper, "
                     + "focus on composition, poses and expressions. Hand-drawn manga style, not a photograph."
            }
        });
        if (!string.IsNullOrWhiteSpace(scene)) sb.AppendLine($"Scene: {Clip(scene, MaxSceneChars)}");
        // Lời thoại chỉ là ngữ cảnh cho hành động và biểu cảm; ràng buộc khoá vẫn cấm chữ trong ảnh
        if (!string.IsNullOrWhiteSpace(script))
            sb.AppendLine("Panel script (use it for action, poses and expressions only; never write these words in the image):")
              .AppendLine(Clip(script, MaxSceneChars));
        if (!backgroundOnly)
            foreach (var c in characters.Where(c => !string.IsNullOrWhiteSpace(c.Appearance)).Take(MaxCharacters))
                sb.AppendLine($"{c.Category switch { BibleEntryCategory.Location => "Location", BibleEntryCategory.Prop => "Prop", _ => "Character" }} {c.Name}: {Clip(c.Appearance!, c.Appearance == c.Description ? MaxDescriptionChars : BibleEntryRevision.MaxVisualDnaChars)}");
        if (hasPreviousPanel)
            sb.AppendLine(PreviousPanelLine);
        if (!string.IsNullOrWhiteSpace(instruction)) sb.AppendLine($"Additional request: {instruction.Trim()}");
        return sb.ToString().Trim();
    }

    /// <summary>Ràng buộc khoá: luôn do server ghép ở cuối, người dùng không xem-sửa được nên không ghi đè được (TASK-425.15).</summary>
    public static string LockedConstraints(AiImageTool tool, bool backgroundOnly, bool hasCharacters, ImageMedium medium = ImageMedium.Sketch)
    {
        // Công cụ biến đổi có chất liệu cố định; "Tạo ảnh từ chữ" theo chất liệu của bước
        var m = tool switch { AiImageTool.LineArt => ImageMedium.Ink, AiImageTool.FlatColor => ImageMedium.Flat, _ => medium };
        var sb = new StringBuilder();
        sb.AppendLine(LockedHeader);
        sb.AppendLine("- No text, letters, speech balloons, sound effects, signatures or watermarks.");
        sb.AppendLine("- One panel only: no panel borders, no multiple panels.");
        if (backgroundOnly) sb.AppendLine("- No people, characters or silhouettes.");
        if (m == ImageMedium.Sketch)
        {
            sb.AppendLine("- Pencil sketch only: grey graphite lines on white paper; no color, no ink, no screentone, no painted shading.");
            sb.AppendLine("- Monochrome: colors named in the scene or character notes (red scarf, pink hair...) are notes for the later Color stage; draw those areas as uncolored lines.");
        }
        if (m == ImageMedium.Ink)
        {
            sb.AppendLine("- Black ink lines on white only: no color, no grey fills.");
            if (tool == AiImageTool.TextToImage)
                sb.AppendLine("- Monochrome: colors named in the scene or character notes are notes for the later Color stage; leave those areas uncolored.");
        }
        if (m == ImageMedium.Flat)
            sb.AppendLine(tool == AiImageTool.FlatColor
                ? "- Flat fills only: no gradients, no rendered shading or lighting; do not redraw or move lines."
                : "- Flat fills only: no gradients, no rendered shading or lighting.");
        if (!backgroundOnly && hasCharacters)
            sb.AppendLine(m is ImageMedium.Sketch or ImageMedium.Ink
                ? "- Characters must match their reference sheets (face, hair, outfit shapes); ignore the sheets' colors."
                : m == ImageMedium.Flat
                    ? "- Character colors must match their reference sheets and the color notes above (skin, hair, eyes, outfit)."
                    : "- Characters must match their reference sheets (face, hair, outfit, colors).");
        return sb.ToString().Trim();
    }

    public static Guid? BibleTarget(AiImageDraft draft) =>
        JsonSerializer.Deserialize<Guid[]>(draft.BibleRevisionIdsJson) is [var id, ..] ? id : null;

    /// <summary>Template Model Sheet Bible (Plan 19 AIIMG-02); đổi nội dung <see cref="BuildModelSheet"/> / <see cref="ModelSheetConstraints"/> thì tăng số.</summary>
    public const string ModelSheetTemplate = "bible-model-sheet@1";

    /// <summary>Phần prompt Model Sheet: loại mục → tên + mô tả của Writer → yêu cầu thêm của Editor.</summary>
    public static string BuildModelSheet(BibleEntryCategory category, string name, string? description, string? instruction)
    {
        var sb = new StringBuilder();
        sb.AppendLine(category switch
        {
            BibleEntryCategory.Location => "Task: draw a manga location design sheet for the setting below: one wide establishing view plus two smaller detail views of key areas.",
            BibleEntryCategory.Prop => "Task: draw a manga prop design sheet for the object below: front, side, back and three-quarter views, plus one close-up of an important detail.",
            _ => "Task: draw a manga character model sheet (turnaround) for the character below: full body front, three-quarter, side and back views standing in a neutral pose, plus three head close-ups with different expressions."
        });
        sb.AppendLine($"Name: {Clip(name, 200)}");
        if (!string.IsNullOrWhiteSpace(description)) sb.AppendLine($"Description: {Clip(description, MaxSceneChars)}");
        if (!string.IsNullOrWhiteSpace(instruction)) sb.AppendLine($"Additional request: {instruction.Trim()}");
        return sb.ToString().Trim();
    }

    /// <summary>Ràng buộc khoá của Model Sheet: một bảng thiết kế trên nền trơn, không chữ, mọi góc nhìn cùng một thiết kế.</summary>
    public static string ModelSheetConstraints(bool hasReference)
    {
        var sb = new StringBuilder();
        sb.AppendLine(LockedHeader);
        sb.AppendLine("- No text, labels, names, arrows, color swatches, signatures or watermarks.");
        sb.AppendLine("- Plain white background; all views on one sheet, evenly spaced, not overlapping, no panel borders.");
        sb.AppendLine("- Every view shows the same design (proportions, face, hair, outfit, colors). Full color, clean manga line art, hand-drawn, not a photograph.");
        if (hasReference) sb.AppendLine("- Keep the design of the reference sheet; only apply the changes described above.");
        return sb.ToString().Trim();
    }

    /// <summary>
    /// Q45 (Plan 19): Editor của Series sinh ảnh thuần cho panel mà không cần giữ ô việc Artist. Ảnh gắn vào bước vẽ Artist cuối
    /// cùng đang bật (StageOrder cao nhất) để <c>FinalArtwork</c> lấy làm ảnh của panel khi đọc, xem trước và xuất file.
    /// null = Series không có bước vẽ nào đang bật.
    /// </summary>
    public static async Task<PipelineStage?> EditorTargetStageAsync(IPanelForgeDbContext db, Guid seriesId, CancellationToken ct) =>
        (await TaskGridRules.LoadStagesAsync(db, seriesId, ct))
        .Where(s => s.IsEnabled && s.AllowedRole == WorkspaceRole.Artist)
        .OrderByDescending(s => s.StageOrder).FirstOrDefault();

    /// <summary>
    /// Prompt gửi model = phần sửa được + ràng buộc khoá. Phần sửa được bị cắt nếu có dòng giả ràng buộc khoá, và cắt bớt để cả prompt
    /// không vượt <see cref="ImageGenRequest.MaxPromptChars"/> (AI service từ chối prompt dài hơn); ràng buộc khoá luôn giữ nguyên.
    /// </summary>
    public static string Compose(string editable, string locked)
    {
        var i = editable.IndexOf(LockedHeader, StringComparison.OrdinalIgnoreCase);
        var head = (i >= 0 ? editable[..i] : editable).Trim();
        var room = Math.Max(0, ImageGenRequest.MaxPromptChars - locked.Length - 1);
        return Clip(head, room) + "\n" + locked;
    }

    private static string Clip(string s, int max) => (s = s.Trim()).Length <= max ? s : s[..max];

    /// <summary>Mô tả cảnh: prompt ảnh đã duyệt của Artist Agent (ImagePrompt mới nhất của chương); chưa có thì hướng dẫn của panel.</summary>
    public static async Task<SceneContext> LoadSceneAsync(IPanelForgeDbContext db, Panel panel, CancellationToken ct,
        bool includePageScript = false)
    {
        var chapterId = await db.Pages.AsNoTracking().Where(p => p.Id == panel.PageId).Select(p => p.ChapterId).FirstAsync(ct);
        var revision = await db.ContentRevisions.AsNoTracking()
            .Where(r => r.ChapterId == chapterId && r.Kind == ContentRevisionKind.ImagePrompt)
            .OrderByDescending(r => r.VersionNumber).FirstOrDefaultAsync(ct);
        var panelPrompt = revision is null ? null
            : AiContentValidator.TryParse<ArtistPromptSet>(revision.PayloadJson, out _)?.Panels.FirstOrDefault(p => p.PanelId == panel.Id);
        if (panelPrompt is not null && !includePageScript)
            return new SceneContext(panelPrompt.Prompt, panelPrompt.ReferenceIds, revision!.Id);

        // Plan 19 §6.8: Series AI không chạy Artist Agent nên thường không có ImagePrompt. Đọc kịch bản đã chốt của panel và mục Bible
        // có mặt trong panel như bàn Artist (GetPanelBibleQuery): người nói + liên kết bôi đen, bỏ mục đám đông.
        var lines = await db.ScriptLines.AsNoTracking().Where(l => l.PanelId == panel.Id).OrderBy(l => l.LineOrder)
            .Select(l => new { l.Id, l.Kind, l.SpeakerLabel, l.Text }).ToListAsync(ct);
        if (lines.Count == 0 && panelPrompt is null) return new SceneContext(panel.Direction, [], null);

        var script = new StringBuilder();
        foreach (var l in lines.Where(l => l.Kind != ScriptLineKind.Sfx && !string.IsNullOrWhiteSpace(l.Text)))
        {
            var who = string.IsNullOrWhiteSpace(l.SpeakerLabel) ? "Someone" : SpeakerResolver.StripThoughtSuffix(l.SpeakerLabel).Trim();
            script.AppendLine(l.Kind switch
            {
                ScriptLineKind.Dialogue => $"- {who} says: {l.Text!.Trim()}",
                ScriptLineKind.Thought => $"- {who} thinks: {l.Text!.Trim()}",
                ScriptLineKind.Narration => $"- Caption: {l.Text!.Trim()}",
                _ => $"- Action: {l.Text!.Trim()}"
            });
        }

        var ids = await db.Pages.AsNoTracking().Where(p => p.Id == panel.PageId)
            .Select(p => new { p.ChapterId, p.Chapter.SeriesId }).FirstAsync(ct);
        var lineIds = lines.Select(l => l.Id).ToList();
        var speakers = lines.Where(l => l.Kind is ScriptLineKind.Dialogue or ScriptLineKind.Thought && !string.IsNullOrWhiteSpace(l.SpeakerLabel))
            .Select(l => SpeakerResolver.NormalizeSpeaker(l.SpeakerLabel)).Where(s => s.Length > 0).Distinct().ToList();
        var linked = await db.ScriptLineBibleLinks.AsNoTracking().Where(k => lineIds.Contains(k.ScriptLineId))
            .Select(k => k.BibleEntryId).Distinct().ToListAsync(ct);
        if (panelPrompt != null) linked.AddRange(panelPrompt.ReferenceIds);
        var candidates = await db.BibleEntries.AsNoTracking()
            .Where(e => e.SeriesBible.SeriesId == ids.SeriesId
                && (e.Category == BibleEntryCategory.Character || e.Category == BibleEntryCategory.Location || e.Category == BibleEntryCategory.Prop)
                && (linked.Contains(e.Id) || (e.Category == BibleEntryCategory.Character && speakers.Contains(e.NormalizedName))))
            .Select(e => new { e.Id, e.Category, e.Name, e.IsCrowd }).ToListAsync(ct);
        var candidateIds = candidates.Select(e => e.Id).ToList();
        var crowdAtBind = await db.ChapterBibleBindings.AsNoTracking()
            .Where(b => b.ChapterId == ids.ChapterId && candidateIds.Contains(b.BibleEntryId))
            .ToDictionaryAsync(b => b.BibleEntryId, b => b.IsCrowdAtBind, ct);
        // Nhân vật trước (ảnh sheet bị giới hạn số lượng), rồi địa điểm, đạo cụ
        var entryIds = candidates.Where(e => crowdAtBind.TryGetValue(e.Id, out var crowd) ? !crowd : !e.IsCrowd)
            .OrderBy(e => e.Category).ThenBy(e => e.Name).Select(e => e.Id).ToList();
        return new SceneContext(panelPrompt?.Prompt ?? panel.Direction, entryIds, panelPrompt == null ? null : revision!.Id,
            script.Length == 0 ? null : script.ToString().Trim());
    }

    /// <summary>
    /// Dấu vân tay dữ liệu panel mà prompt dựa vào (TASK-425.31, KE_HOACH mục 6): mô tả cảnh + nhân vật (tên, mô tả, bản Bible).
    /// Không tính yêu cầu riêng của người dùng, cũng không tính Visual DNA: nó suy ra từ ảnh của cùng bản Bible, rút xong muộn không được
    /// biến nháp đang chờ thành "nội dung cũ". Ảnh chỉ nền không gửi nhân vật nên không tính nhân vật.
    /// </summary>
    public static string ContentFingerprint(SceneContext scene, IReadOnlyList<CharacterContext> characters)
    {
        var sb = new StringBuilder(scene.Scene?.Trim() ?? "");
        if (!string.IsNullOrWhiteSpace(scene.Script)) sb.Append("\nscript:").Append(scene.Script.Trim());
        foreach (var c in characters.OrderBy(c => c.EntryId))
            sb.Append('\n').Append(c.EntryId).Append('|').Append(c.Name).Append('|').Append(c.Description).Append('|').Append(c.RevisionId);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>Dấu vân tay hiện tại của panel cho nháp (cùng cách ghép như lúc tạo nháp).</summary>
    public static async Task<string> CurrentContentFingerprintAsync(IPanelForgeDbContext db, Panel panel, Guid chapterId,
        bool backgroundOnly, CancellationToken ct)
    {
        var scene = await LoadSceneAsync(db, panel, ct);
        var characters = backgroundOnly ? [] : await LoadCharactersAsync(db, panel.Id, chapterId, scene.EntryIds, ct);
        return ContentFingerprint(scene, characters);
    }

    /// <summary>
    /// Tính lúc đọc, không lưu: đầu vào đã cũ khi bản đã duyệt hiện hành của bước trước khác bản lúc sinh (bước trước bị mở lại / duyệt
    /// lại); nội dung cũ khi dấu vân tay panel đổi. Chỉ tính cho nháp còn chờ (Queued/Running/Ready); nháp đã xong chỉ trả nguồn đầu vào.
    /// </summary>
    public static async Task<Dictionary<Guid, AiImageDraftFreshness>> FreshnessAsync(IPanelForgeDbContext db, IReadOnlyList<AiImageDraft> drafts,
        CancellationToken ct)
    {
        var result = new Dictionary<Guid, AiImageDraftFreshness>();
        if (drafts.Count == 0) return result;
        var inputIds = drafts.Where(d => d.InputAssetReferenceId != null).Select(d => d.InputAssetReferenceId!.Value).Distinct().ToList();
        var inputs = await db.AssetReferences.AsNoTracking().Where(r => inputIds.Contains(r.Id))
            .Select(r => new { r.Id, r.PipelineStageId, r.VersionNumber }).ToListAsync(ct);
        var stageIds = inputs.Select(i => i.PipelineStageId).Distinct().ToList();
        var stageNames = await db.PipelineStages.AsNoTracking().Where(s => stageIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var panelIds = drafts.Select(d => d.PanelId).Distinct().ToList();
        var panels = await db.Panels.AsNoTracking().Where(p => panelIds.Contains(p.Id)).ToListAsync(ct);
        var currentInput = new Dictionary<(Guid? Panel, Guid Page, Guid Stage), Guid?>();
        var fingerprints = new Dictionary<(Guid Panel, bool Background), string>();
        var pageFingerprints = new Dictionary<Guid, string>();
        var pageInputs = new Dictionary<(Guid, Guid), ApprovedPriorPageInput>();

        foreach (var d in drafts)
        {
            var pending = d.Status is AiImageDraftStatus.Queued or AiImageDraftStatus.Running or AiImageDraftStatus.Ready;
            var input = inputs.FirstOrDefault(i => i.Id == d.InputAssetReferenceId);
            bool? inputCurrent = null;
            if (d.ChapterId is not { } chapterId || d.PageId is not { } pageId) continue;
            if (pending && d.Kind is AiImageDraftKind.Page or AiImageDraftKind.Patch
                && d.PipelineStageId is { } pageStage && d.Tool is AiImageTool.LineArt or AiImageTool.FlatColor)
            {
                if (!pageInputs.TryGetValue((pageId, pageStage), out var prior))
                    pageInputs[(pageId, pageStage)] = prior = await ResolveApprovedPriorPageInputAsync(db, chapterId, pageId, pageStage, ct);
                inputCurrent = MatchesPageInput(d, prior);
            }
            else if (pending && d.PipelineStageId is { } stageId && d.InputAssetReferenceId is { } inputId
                && (d.PanelId is null || input is not null))
            {
                var key = (d.PanelId, pageId, stageId);
                if (!currentInput.TryGetValue(key, out var cur))
                    currentInput[key] = cur = d.PanelId is { } panelId
                        ? (await ApprovedPriorInputAsync(db, chapterId, pageId, panelId, stageId, ct))?.Id
                        : (await ResolveApprovedPriorPageInputAsync(db, chapterId, pageId, stageId, ct)).ReferenceId;
                inputCurrent = cur == inputId;
            }
            bool? contentChanged = null;
            if (pending && d.PanelId is not null && d.ContentFingerprint is not null && panels.FirstOrDefault(p => p.Id == d.PanelId) is { } panel)
            {
                if (!fingerprints.TryGetValue((panel.Id, d.BackgroundOnly), out var now))
                    fingerprints[(panel.Id, d.BackgroundOnly)] = now =
                        await CurrentContentFingerprintAsync(db, panel, chapterId, d.BackgroundOnly, ct);
                contentChanged = now != d.ContentFingerprint;
            }
            if (pending && d.Kind is AiImageDraftKind.Page or AiImageDraftKind.Patch && d.ContentFingerprint != null)
            {
                if (!pageFingerprints.TryGetValue(pageId, out var now))
                {
                    var pagePanels = await db.Panels.AsNoTracking().Where(p => p.PageId == pageId).ToListAsync(ct);
                    pageFingerprints[pageId] = now = (await AiPageContent.LoadAsync(db, d.SeriesId, chapterId, pagePanels, ct)).ContentFingerprint();
                }
                contentChanged = now != d.ContentFingerprint;
            }
            result[d.Id] = new AiImageDraftFreshness(input is null ? null : stageNames.GetValueOrDefault(input.PipelineStageId),
                input?.VersionNumber, inputCurrent, contentChanged);
        }
        return result;
    }

    /// <summary>Nhân vật trong panel với bản Bible hiệu lực tại panel (cùng nguồn với kiểm ảnh Vision); giữ thứ tự của prompt.</summary>
    public static async Task<List<CharacterContext>> LoadCharactersAsync(
        IPanelForgeDbContext db, Guid panelId, Guid chapterId, IReadOnlyList<Guid> entryIds, CancellationToken ct)
    {
        if (entryIds.Count == 0) return [];
        var entries = await db.BibleEntries.AsNoTracking().Include(e => e.Revisions)
            .Where(e => entryIds.Contains(e.Id)).ToListAsync(ct);
        var sheets = await BibleImageReader.PickSheetsAsync(db, panelId, chapterId, entries, ct);
        var byId = entries.ToDictionary(e => e.Id);
        return entryIds.Distinct().Where(byId.ContainsKey)
            .Select(id => new CharacterContext(id, byId[id].Name, SnapshotDescription(sheets[id].Revision) ?? byId[id].Description,
                sheets[id].Revision?.Id, byId[id].Category, sheets[id].Revision?.VisualDna)).ToList();
    }

    /// <summary>Mô tả của đúng bản Bible hiệu lực (biến thể "Lúc nhỏ" khác mô tả hiện tại của mục), như GetPanelBibleQuery.</summary>
    internal static string? SnapshotDescription(BibleEntryRevision? revision)
    {
        if (string.IsNullOrWhiteSpace(revision?.SnapshotJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(revision.SnapshotJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && (doc.RootElement.TryGetProperty("Description", out var d) || doc.RootElement.TryGetProperty("description", out d))
                   && d.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(d.GetString())
                ? d.GetString() : null;
        }
        catch (JsonException)
        {
            return null; // snapshot cũ không phải JSON: dùng mô tả hiện tại của mục
        }
    }

    public static bool MatchesPageInput(AiImageDraft draft, ApprovedPriorPageInput current) =>
        current.Reason is null && current.ReferenceId == draft.InputAssetReferenceId
        && current.SourceReferenceIds.SequenceEqual(JsonSerializer.Deserialize<Guid[]>(draft.InputSourceReferenceIdsJson) ?? []);

    internal sealed record SheetSource(Guid EntryId, Guid? RevisionId, IReadOnlyList<int> PanelNumbers);
    internal sealed record MissingSheet(SheetSource Source, string Reason);
    internal sealed record SheetResult(List<ImageReference> References, List<MissingSheet> Missing);

    /// <summary>Đọc đúng từng cặp mục và biến thể đã chốt, gộp các khung dùng chung một ảnh.</summary>
    public static async Task<SheetResult> LoadSheetsAsync(IPanelForgeDbContext db, IAssetStorage storage, Guid seriesId,
        IReadOnlyList<SheetSource> sources, int max, bool requireCanon, CancellationToken ct)
    {
        var result = new SheetResult([], []);
        if (sources.Count == 0 || (!requireCanon && max <= 0)) return result;
        var pairs = sources.GroupBy(s => (s.EntryId, s.RevisionId))
            .Select(g => new SheetSource(g.Key.EntryId, g.Key.RevisionId,
                g.SelectMany(s => s.PanelNumbers).Distinct().Order().ToList())).ToList();
        var entryIds = pairs.Select(s => s.EntryId).Distinct().ToList();
        var revisionIds = pairs.Where(s => s.RevisionId.HasValue).Select(s => s.RevisionId!.Value).ToList();
        var query = db.BibleEntries.AsNoTracking().Where(e => entryIds.Contains(e.Id));
        if (requireCanon)
            query = query.Where(e => db.SeriesBibles.Any(b => b.SeriesId == seriesId && b.Id == e.SeriesBibleId));
        var entries = await query.Select(e => new { e.Id, e.Name, e.Category, e.ReferenceImageUrl }).ToDictionaryAsync(e => e.Id, ct);
        var revisions = await db.BibleEntryRevisions.AsNoTracking().Where(r => revisionIds.Contains(r.Id))
            .Select(r => new { r.Id, r.BibleEntryId, r.StageName, r.ReviewStatus, r.ConceptImageUrl })
            .ToDictionaryAsync(r => r.Id, ct);

        // Thứ tự gửi sheet Bible: Nhân vật → Địa điểm → Đạo cụ (giữ nguyên thứ tự tương đối trong từng loại).
        var orderedPairs = pairs
            .OrderBy(p => entries.TryGetValue(p.EntryId, out var e) ? SheetCategoryOrder(e.Category) : int.MaxValue)
            .ToList();

        foreach (var source in orderedPairs)
        {
            if (result.References.Count >= max)
            {
                if (!requireCanon) break;
                result.Missing.Add(new(source, "Vượt giới hạn số ảnh tham chiếu."));
                continue;
            }
            if (!entries.TryGetValue(source.EntryId, out var entry))
            {
                if (requireCanon) result.Missing.Add(new(source, "Không tìm thấy mục Bible trong bộ truyện."));
                continue;
            }
            var revision = source.RevisionId is { } id ? revisions.GetValueOrDefault(id) : null;
            if (revision?.BibleEntryId != entry.Id) revision = null;
            if (requireCanon && revision?.ReviewStatus != BibleRevisionStatus.CanonLocked)
            {
                result.Missing.Add(new(source, $"{entry.Name}: không có đúng biến thể đã khoá Canon."));
                continue;
            }
            var url = revision?.ConceptImageUrl;
            if (string.IsNullOrWhiteSpace(url))
            {
                if (requireCanon)
                {
                    result.Missing.Add(new(source, $"{entry.Name}: biến thể đã khoá chưa có ảnh concept."));
                    continue;
                }
                url = entry.ReferenceImageUrl;
            }
            byte[]? bytes;
            try { bytes = await BibleImageReader.ReadAsync(db, storage, seriesId, url, ct); }
            catch (Exception ex) when (requireCanon && ex is IOException or HttpRequestException)
            {
                result.Missing.Add(new(source, $"{entry.Name}: không đọc được kho ảnh concept."));
                continue;
            }
            var mime = bytes is { Length: > 0 and <= MaxReferenceBytes } ? AssetRules.DetectImageContentType(bytes) : null;
            if (mime is null)
            {
                if (requireCanon) result.Missing.Add(new(source, $"{entry.Name}: không đọc được ảnh concept hợp lệ."));
                continue;
            }
            var label = entry.Name;
            if (revision is not null && pairs.Count(p => p.EntryId == entry.Id) > 1) label += $" ({revision.StageName})";
            if (source.PanelNumbers.Count > 0) label += $" – khung {string.Join(", ", source.PanelNumbers)}";
            result.References.Add(new ImageReference(label, mime, Convert.ToBase64String(bytes!), ImageCategoryOf(entry.Category)));
        }
        return result;
    }

    private static int SheetCategoryOrder(BibleEntryCategory category) => category switch
    {
        BibleEntryCategory.Character => 0,
        BibleEntryCategory.Location => 1,
        BibleEntryCategory.Prop => 2,
        _ => 3
    };

    private static string ImageCategoryOf(BibleEntryCategory category) => category switch
    {
        BibleEntryCategory.Location => ImageReference.CategoryLocation,
        BibleEntryCategory.Prop => ImageReference.CategoryProp,
        _ => ImageReference.CategoryCharacter
    };

    private const string MissingPrior = "Không xác định được bản đã duyệt của bước trước";

    // Chỉ đọc metadata. Không dùng trạng thái của lần nộp cũ sau khi ô bị mở lại.
    private static async Task<(List<AssetReference> References, string? Reason)> ApprovedPriorReferencesAsync(
        IPanelForgeDbContext db, Guid chapterId, Guid pageId, Guid stageId, CancellationToken ct)
    {
        var stage = await db.PipelineStages.AsNoTracking().FirstOrDefaultAsync(s => s.Id == stageId, ct);
        if (stage is null) return ([], $"{MissingPrior}: không tìm thấy công đoạn.");
        var pipeline = await db.PipelineStages.AsNoTracking()
            .Where(s => s.PipelineDefinitionId == stage.PipelineDefinitionId).ToListAsync(ct);
        var artists = StageDependencies.DirectPrerequisites(stage, pipeline)
            .Where(s => s.AllowedRole == WorkspaceRole.Artist).ToList();
        if (artists is not [var prior])
            return ([], $"{MissingPrior}: cần đúng một công đoạn Artist liền trước.");

        // Ô riêng của trang, kể cả khi đã mở lại, được xét trước ô chung cả chương.
        var cell = await db.StageTasks.AsNoTracking()
            .Where(t => t.ChapterId == chapterId && t.PipelineStageId == prior.Id && (t.PageId == pageId || t.PageId == null))
            .OrderBy(t => t.PageId == null)
            .Select(t => new { t.Id, t.Status, t.IsInputOutdated, t.CurrentSubmissionId }).FirstOrDefaultAsync(ct);
        if (cell is not { Status: StageTaskStatus.Approved, IsInputOutdated: false, CurrentSubmissionId: { } submissionId })
            return ([], $"{MissingPrior}: ô chưa được duyệt hoặc đầu vào đã cũ.");

        var ids = await db.StageTaskSubmissions.AsNoTracking()
            .Where(s => s.Id == submissionId && s.StageTaskId == cell.Id && s.ChapterId == chapterId
                        && s.Status == SubmissionStatus.Approved)
            .Select(s => s.ArtworkReferenceIds).FirstOrDefaultAsync(ct);
        if (ids is not { Count: > 0 }) return ([], $"{MissingPrior}: lần nộp hiện tại chưa được duyệt hoặc không có ảnh.");

        var refs = await db.AssetReferences.AsNoTracking()
            .Where(r => ids.Contains(r.Id) && r.ChapterId == chapterId && r.PageId == pageId && r.PipelineStageId == prior.Id)
            .ToListAsync(ct);
        var whole = refs.Where(r => r.PanelId == null).ToList();
        if (whole.Count > 1) return ([], $"{MissingPrior}: có nhiều ảnh cả trang.");
        if (whole.Count == 1) return (whole, null);
        return (refs.GroupBy(r => r.PanelId).Select(g => g.MaxBy(r => r.VersionNumber)!).ToList(), null);
    }

    /// <summary>Nháp panel chỉ cần bản cả trang hoặc ảnh của chính panel đó.</summary>
    public static async Task<AssetReference?> ApprovedPriorInputAsync(
        IPanelForgeDbContext db, Guid chapterId, Guid pageId, Guid panelId, Guid stageId, CancellationToken ct)
    {
        var (refs, _) = await ApprovedPriorReferencesAsync(db, chapterId, pageId, stageId, ct);
        if (refs is [{ PanelId: null } whole]) return whole;
        var part = refs.Find(r => r.PanelId == panelId);
        return part is not null && await db.Panels.AsNoTracking()
            .AnyAsync(p => p.Id == panelId && p.PageId == pageId && !p.IsDeleted, ct) ? part : null;
    }

    public static async Task<ApprovedPriorPageInput> ResolveApprovedPriorPageInputAsync(
        IPanelForgeDbContext db, Guid chapterId, Guid pageId, Guid stageId, CancellationToken ct)
    {
        var (refs, reason) = await ApprovedPriorReferencesAsync(db, chapterId, pageId, stageId, ct);
        if (reason is not null) return new(null, [], reason);
        if (refs is [{ PanelId: null } whole]) return new(whole.Id, [whole.Id], null);

        var panels = await db.Panels.AsNoTracking().Where(p => p.PageId == pageId && !p.IsDeleted)
            .OrderBy(p => p.ReadingOrder).Select(p => p.Id).ToListAsync(ct);
        var byPanel = refs.ToDictionary(r => r.PanelId!.Value, r => r.Id);
        if (panels.Count == 0 || !panels.All(byPanel.ContainsKey))
            return new(null, [], $"{MissingPrior}: chưa có đủ ảnh cho mọi panel của trang.");
        return new(null, panels.Select(id => byPanel[id]).ToList(), null);
    }

    /// <summary>Worker đọc đúng các ảnh đã chọn. Không gửi trang ghép thiếu khung cho AI.</summary>
    public static async Task<ExportPageImage> BuildApprovedPriorPageInputAsync(
        IPanelForgeDbContext db, IAssetStorage storage, IPageLetteringCompositor compositor,
        Guid pageId, ApprovedPriorPageInput input, CancellationToken ct)
    {
        if (input.Reason is not null || input.SourceReferenceIds.Count == 0)
            throw new InvalidOperationException(input.Reason ?? MissingPrior);
        var page = await db.Pages.AsNoTracking().Where(p => p.Id == pageId)
            .Select(p => new { p.PageNumber, p.WidthPx, p.HeightPx }).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException(MissingPrior);
        var sources = await (
            from r in db.AssetReferences.AsNoTracking()
            where r.PageId == pageId && input.SourceReferenceIds.Contains(r.Id)
            join a in db.Assets.AsNoTracking() on r.AssetId equals a.Id
            select new { r.Id, r.PanelId, a.StorageKey, a.ContentType }).ToDictionaryAsync(r => r.Id, ct);
        if (sources.Count != input.SourceReferenceIds.Count) throw new InvalidOperationException(MissingPrior);

        async Task<byte[]> ReadAsync(string key)
        {
            await using var stream = await storage.OpenReadAsync(key, ct)
                ?? throw new FileNotFoundException("Không tìm thấy tệp ảnh đã duyệt của bước trước.");
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, ct);
            if (buffer.Length == 0) throw new InvalidDataException("Tệp ảnh đã duyệt của bước trước bị rỗng.");
            return buffer.ToArray();
        }

        if (input.ReferenceId is { } id)
        {
            var whole = sources[id];
            return new(page.PageNumber, await ReadAsync(whole.StorageKey), whole.ContentType);
        }

        var panels = await db.Panels.AsNoTracking().Where(p => p.PageId == pageId && !p.IsDeleted)
            .OrderBy(p => p.PanelNumber).Select(p => new { p.Id, p.BoundingBox }).ToListAsync(ct);
        var parts = sources.Values.ToDictionary(r => r.PanelId!.Value);
        if (panels.Count != parts.Count || panels.Any(p => !parts.ContainsKey(p.Id)))
            throw new InvalidOperationException(MissingPrior);
        int width = page.WidthPx > 0 ? page.WidthPx : 1200, height = page.HeightPx > 0 ? page.HeightPx : 1800;
        var layers = new List<PagePanelLayer>();
        foreach (var panel in panels)
        {
            var box = PanelBox.Parse(panel.BoundingBox, width, height);
            layers.Add(new PagePanelLayer(await ReadAsync(parts[panel.Id].StorageKey),
                box.X, box.Y, box.Width, box.Height, box.Corners, box.Borderless));
        }
        return compositor.ComposePanels(page.PageNumber, width, height, layers);
    }

    /// <summary>
    /// Mục 12 bậc 8 (TASK-451): version đã duyệt mới nhất của panel liền trước trên CÙNG TRANG khi hai panel gắn CÙNG mục Bible loại
    /// Location, ưu tiên bước muộn nhất đã duyệt. Không lùi sang trang trước; panel không gắn Location thì trả null.
    /// </summary>
    public static async Task<AssetReference?> PreviousPanelArtworkAsync(
        IPanelForgeDbContext db, Guid chapterId, Panel panel, Page page, CancellationToken ct)
    {
        var prev = await db.Panels.AsNoTracking()
            .Where(p => p.PageId == page.Id && p.ReadingOrder < panel.ReadingOrder && !p.IsDeleted)
            .OrderByDescending(p => p.ReadingOrder)
            .FirstOrDefaultAsync(ct);
        if (prev is null) return null;

        if (!await SharesBibleLocationAsync(db, chapterId, panel.Id, prev.Id, ct))
            return null;

        var approvedStages = await db.StageTasks.AsNoTracking().Where(t => t.ChapterId == chapterId && t.PageId == prev.PageId
            && t.Status == StageTaskStatus.Approved).Select(t => t.PipelineStageId).ToListAsync(ct);
        if (approvedStages.Count == 0) return null;
        var order = await db.PipelineStages.AsNoTracking().Where(s => approvedStages.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.StageOrder, ct);
        var versions = await db.AssetReferences.AsNoTracking()
            .Where(r => r.PageId == prev.PageId && (r.PanelId == prev.Id || r.PanelId == null) && approvedStages.Contains(r.PipelineStageId))
            .ToListAsync(ct);
        return versions.OrderByDescending(r => order.GetValueOrDefault(r.PipelineStageId)).ThenBy(r => r.PanelId == null ? 1 : 0)
            .ThenByDescending(r => r.VersionNumber).FirstOrDefault();
    }

    private static async Task<bool> SharesBibleLocationAsync(
        IPanelForgeDbContext db, Guid chapterId, Guid panelId, Guid prevPanelId, CancellationToken ct)
    {
        var currentEntries = new HashSet<Guid>();
        var prevEntries = new HashSet<Guid>();

        var lines = await db.ScriptLines.AsNoTracking()
            .Where(l => (l.PanelId == panelId || l.PanelId == prevPanelId) && !l.IsDeleted)
            .Select(l => new { l.Id, l.PanelId })
            .ToListAsync(ct);
        if (lines.Count > 0)
        {
            var lineToPanel = lines.ToDictionary(l => l.Id, l => l.PanelId);
            var lineIds = lineToPanel.Keys.ToList();
            var links = await db.ScriptLineBibleLinks.AsNoTracking()
                .Where(k => lineIds.Contains(k.ScriptLineId) && !k.IsDeleted)
                .Select(k => new { k.ScriptLineId, k.BibleEntryId })
                .ToListAsync(ct);
            foreach (var link in links)
                (lineToPanel[link.ScriptLineId] == panelId ? currentEntries : prevEntries).Add(link.BibleEntryId);
        }

        var revision = db.ContentRevisions is null ? null
            : await db.ContentRevisions.AsNoTracking()
                .Where(r => r.ChapterId == chapterId && r.Kind == ContentRevisionKind.ImagePrompt)
                .OrderByDescending(r => r.VersionNumber)
                .FirstOrDefaultAsync(ct);
        var promptSet = revision is null ? null : AiContentValidator.TryParse<ArtistPromptSet>(revision.PayloadJson, out _);
        if (promptSet is not null)
        {
            foreach (var id in promptSet.Panels.FirstOrDefault(p => p.PanelId == panelId)?.ReferenceIds ?? [])
                currentEntries.Add(id);
            foreach (var id in promptSet.Panels.FirstOrDefault(p => p.PanelId == prevPanelId)?.ReferenceIds ?? [])
                prevEntries.Add(id);
        }

        if (currentEntries.Count == 0 || prevEntries.Count == 0) return false;
        currentEntries.IntersectWith(prevEntries);
        if (currentEntries.Count == 0) return false;
        var sharedIds = currentEntries.ToList();
        return await db.BibleEntries.AsNoTracking()
            .AnyAsync(e => sharedIds.Contains(e.Id) && e.Category == BibleEntryCategory.Location && !e.IsDeleted, ct);
    }

    /// <summary>Vị trí trong hàng đợi toàn hệ thống (1 = chạy kế tiếp); 0 khi không còn Queued.</summary>
    public static async Task<int> QueuePositionAsync(IPanelForgeDbContext db, AiImageDraft d, CancellationToken ct) =>
        d.Status != AiImageDraftStatus.Queued ? 0
            : await db.AiImageDrafts.AsNoTracking().CountAsync(x => x.Status == AiImageDraftStatus.Queued && x.CreatedAt <= d.CreatedAt, ct);
}
