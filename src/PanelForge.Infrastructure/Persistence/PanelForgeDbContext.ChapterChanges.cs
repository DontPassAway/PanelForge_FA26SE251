using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Preview;
using PanelForge.Domain.Entities.Publishing;
using PanelForge.Domain.Entities.Workflow;

namespace PanelForge.Infrastructure.Persistence;

public sealed partial class PanelForgeDbContext
{
    private readonly HashSet<Guid> _uncommittedChapterChanges = [];

    internal Task RecordChapterChangesAsync(IReadOnlyCollection<Guid> chapterIds)
    {
        if (_chapterChanges is null || chapterIds.Count == 0) return Task.CompletedTask;
        if (Database.CurrentTransaction is null) return _chapterChanges.RecordAsync(chapterIds);

        _uncommittedChapterChanges.UnionWith(chapterIds);
        return Task.CompletedTask;
    }

    internal Guid[] TakeChapterChanges()
    {
        var changes = _uncommittedChapterChanges.ToArray();
        _uncommittedChapterChanges.Clear();
        return changes;
    }

    private async Task<Guid[]> ResolveChangedChaptersAsync(List<EntityEntry> tracked, CancellationToken ct)
    {
        var chapterIds = new HashSet<Guid>();
        var pageIds = new HashSet<Guid>();
        var panelIds = new HashSet<Guid>();
        var sceneIds = new HashSet<Guid>();
        var lineIds = new HashSet<Guid>();

        foreach (var entry in tracked)
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;

            Guid? chapterId = entry.Entity switch
            {
                Chapter chapter => chapter.Id,
                Page page => page.ChapterId,
                AssetReference artwork => artwork.ChapterId,
                Scene scene => scene.ChapterId,
                ChapterScript script => script.ChapterId,
                ChapterScriptWorkingCopy draft => draft.ChapterId,
                ScriptVersion version => version.ChapterId,
                SubmittedScriptManifest manifest => manifest.ChapterId,
                ScriptComment comment => comment.ChapterId,
                ChapterBibleBinding binding => binding.ChapterId,
                ChapterSnapshot snapshot => snapshot.ChapterId,
                ChapterEdition edition => edition.ChapterId,
                PageTranslationReview translation => translation.ChapterId,
                EditionBalloonChangeRequest correction => correction.ChapterId,
                Assignment assignment => assignment.ChapterId,
                StageTask task => task.ChapterId,
                StageTaskLot lot => lot.ChapterId,
                StageTaskSubmission submission => submission.ChapterId,
                Submission submission => submission.ChapterId,
                ChangeRequest change => change.ChapterId,
                ChapterReview review => review.ChapterId,
                PreviewLink link => link.ChapterId,
                PreviewFeedback feedback => feedback.ChapterId,
                PageComment comment => comment.ChapterId,
                ConsistencyFinding finding => finding.ChapterId,
                ContentRevision revision => revision.ChapterId,
                AiWorkflowRun run => run.ChapterId,
                AiSuggestion suggestion => suggestion.ChapterId,
                AiImageDraft draft => draft.ChapterId,
                AiPageReview review => review.ChapterId,
                AiChapterSubmission submission => submission.ChapterId,
                ExportJob export => export.ChapterId,
                _ => null
            };
            if (chapterId is { } id && id != Guid.Empty) chapterIds.Add(id);

            switch (entry.Entity)
            {
                case Panel panel:
                    pageIds.Add(panel.PageId);
                    break;
                case PageKeepOutZones zones:
                    pageIds.Add(zones.PageId);
                    break;
                case AiImageDraftDownload download:
                    pageIds.Add(download.PageId);
                    break;
                case StageProgress or PanelBibleVariant:
                    if (entry.Property("PanelId").CurrentValue is Guid currentPanelId)
                        panelIds.Add(currentPanelId);
                    if (entry.Property("PanelId").OriginalValue is Guid originalPanelId)
                        panelIds.Add(originalPanelId);
                    break;
                case ScriptLine line:
                    sceneIds.Add(line.SceneId);
                    break;
                case ScriptLineBibleLink link:
                    lineIds.Add(link.ScriptLineId);
                    break;
            }
        }

        if (lineIds.Count > 0)
        {
            foreach (var line in tracked.Select(e => e.Entity).OfType<ScriptLine>())
                if (lineIds.Remove(line.Id)) sceneIds.Add(line.SceneId);
            if (lineIds.Count > 0)
                sceneIds.UnionWith(await ScriptLines.IgnoreQueryFilters().Where(l => lineIds.Contains(l.Id))
                    .Select(l => l.SceneId).ToListAsync(ct));
        }

        if (sceneIds.Count > 0)
        {
            foreach (var scene in tracked.Select(e => e.Entity).OfType<Scene>())
                if (sceneIds.Remove(scene.Id)) chapterIds.Add(scene.ChapterId);
            if (sceneIds.Count > 0)
                chapterIds.UnionWith(await Scenes.IgnoreQueryFilters().Where(s => sceneIds.Contains(s.Id))
                    .Select(s => s.ChapterId).ToListAsync(ct));
        }

        if (panelIds.Count > 0)
        {
            foreach (var panel in tracked.Select(e => e.Entity).OfType<Panel>())
                if (panelIds.Remove(panel.Id)) pageIds.Add(panel.PageId);
            if (panelIds.Count > 0)
                pageIds.UnionWith(await Panels.IgnoreQueryFilters().Where(p => panelIds.Contains(p.Id))
                    .Select(p => p.PageId).ToListAsync(ct));
        }

        if (pageIds.Count > 0)
        {
            foreach (var page in tracked.Select(e => e.Entity).OfType<Page>())
                if (pageIds.Remove(page.Id)) chapterIds.Add(page.ChapterId);
            if (pageIds.Count > 0)
                chapterIds.UnionWith(await Pages.IgnoreQueryFilters().Where(p => pageIds.Contains(p.Id))
                    .Select(p => p.ChapterId).ToListAsync(ct));
        }

        return chapterIds.ToArray();
    }
}
