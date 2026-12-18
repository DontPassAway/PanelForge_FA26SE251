using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using static PanelForge.Application.Features.AiImages.Common.AiImageDraftRules;

namespace PanelForge.Application.Features.AiImages.Common;

internal sealed record PageScene(Guid PanelId, int Number, SceneContext Scene, IReadOnlyList<CharacterContext> Characters);
internal sealed record PageSheet(SheetSource Source, string Name, string? Variant, bool HasCanon, Guid[] PanelIds);
internal sealed record AiPageContent(IReadOnlyList<PageScene> Scenes, IReadOnlyList<PageSheet> Sheets)
{
    public static async Task<AiPageContent> LoadAsync(IPanelForgeDbContext db, Guid seriesId, Guid chapterId,
        IReadOnlyList<Panel> panels, CancellationToken ct)
    {
        var scenes = new List<PageScene>();
        var sheets = new List<PageSheet>();
        foreach (var panel in panels.OrderBy(p => p.ReadingOrder).ThenBy(p => p.Id))
        {
            var scene = await LoadSceneAsync(db, panel, ct, includePageScript: true);
            var characters = new List<CharacterContext>();
            scenes.Add(new(panel.Id, panel.ReadingOrder, scene, characters));
            if (scene.EntryIds.Count == 0) continue;
            var ids = scene.EntryIds.Distinct().ToList();
            var entries = await db.BibleEntries.AsNoTracking().Include(e => e.Revisions)
                .Where(e => e.SeriesBible.SeriesId == seriesId && ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
            var picked = await BibleImageReader.PickSheetsAsync(db, panel.Id, chapterId, entries.Values, ct, requireCanon: true);
            foreach (var id in ids)
            {
                if (!entries.TryGetValue(id, out var entry) || !entry.IsVisualDesign) continue;
                var (revision, url) = picked[id];
                characters.Add(new(id, entry.Name, SnapshotDescription(revision) ?? entry.Description, revision?.Id, entry.Category));
                sheets.Add(new(new(id, revision?.Id, [panel.ReadingOrder]), entry.Name, revision?.StageName, url != null, [panel.Id]));
            }
        }

        var grouped = sheets.GroupBy(s => (s.Source.EntryId, s.Source.RevisionId)).Select(g => g.First() with
        {
            Source = new(g.Key.EntryId, g.Key.RevisionId, g.SelectMany(s => s.Source.PanelNumbers).Distinct().ToArray()),
            PanelIds = g.SelectMany(s => s.PanelIds).ToArray()
        }).ToList();
        return new(scenes, grouped);
    }

    public string ContentFingerprint()
    {
        var text = string.Join("\n", Scenes.Select(s => $"{s.PanelId}:{AiImageDraftRules.ContentFingerprint(s.Scene, s.Characters)}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public static string TemplateFor(AiImageTool tool) => tool switch
    {
        AiImageTool.TextToImage => "page-text-to-image@1",
        AiImageTool.LineArt => "page-line-art@1",
        AiImageTool.FlatColor => "page-flat-color@1",
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    private const string PageLock = LockedHeader + "\nFollow the guide frame exactly. One scene per panel. " +
        "Do not add, remove or resize panels. No text, lettering, speech balloons or drawing outside panels.";

    private static string Clean(string? s)
    {
        var text = s ?? "";
        while (text.Contains(LockedHeader, StringComparison.OrdinalIgnoreCase))
            text = text.Replace(LockedHeader, " ", StringComparison.OrdinalIgnoreCase);
        return text.Trim();
    }

    private static string Take(string s, int count) => count >= s.Length ? s :
        s[..(count > 0 && char.IsHighSurrogate(s[count - 1]) ? count - 1 : count)];

    public string Prompt(AiImageTool tool, string? instruction)
    {
        var task = tool switch
        {
            AiImageTool.TextToImage => "Sketch a monochrome pencil comic page.",
            AiImageTool.LineArt => "Ink the supplied pencil page in black and white.",
            AiImageTool.FlatColor => "Apply flat colors to the supplied ink page.",
            _ => throw new ArgumentOutOfRangeException(nameof(tool))
        };
        var locked = PageLock + (MustBeMonochrome(tool, TemplateFor(tool)) ? " Monochrome only." : "");
        var prefix = task + "\nDialogue is context only, never write these words in the image.\n" + Clean(instruction);
        var labels = Scenes.Select(s => $"\nPanel {s.Number}: ").ToArray();
        var budget = ImageGenRequest.MaxPromptChars - 1 - locked.Length - prefix.Length - labels.Sum(s => s.Length);
        if (budget < Scenes.Count) throw new ArgumentException("Trang quá nhiều khung để tạo prompt.");
        var cast = string.Join(", ", Sheets.Select(s => $"{Clean(s.Name)} ({Clean(s.Variant)})"));
        if (cast.Length > 0) prefix += Take("\nReferences: " + cast, budget / 3);
        budget = ImageGenRequest.MaxPromptChars - 1 - locked.Length - prefix.Length - labels.Sum(s => s.Length);

        // Phân bổ khung ngắn trước để phần dư được chia đều cho các khung còn lại.
        var parts = Scenes.Select(s => Clean(s.Scene.Scene) + "\n" + Clean(s.Scene.Script)).ToArray();
        var remaining = parts.Length;
        foreach (var index in Enumerable.Range(0, parts.Length).OrderBy(j => parts[j].Length))
        {
            parts[index] = Take(parts[index], budget / remaining--);
            budget -= parts[index].Length;
        }
        var editable = prefix + string.Concat(labels.Zip(parts, (label, part) => label + part));
        return Compose(Clean(editable), locked);
    }
}
