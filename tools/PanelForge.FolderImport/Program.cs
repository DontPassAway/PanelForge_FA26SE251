// Nạp một lần các chương đã hoàn chỉnh (ảnh trang có sẵn thoại) vào một bộ truyện, theo manifest.json.
// Trang có thể kèm ảnh bản dịch (translations: {"en": "..."}) để phát hành thêm ấn bản ngôn ngữ đó.
// Chạy trong container api-main để dùng đúng cấu hình DB và AssetStorage của môi trường đó:
//   dotnet PanelForge.FolderImport.dll <thư mục chứa manifest.json> [--apply]
// Mặc định chỉ chạy thử (in kế hoạch, không ghi). Chương đã có số trùng trong bộ truyện thì bỏ qua.
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PanelForge.Application;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.AI.Contracts;
using PanelForge.Application.Features.Chapters.Commands.SetChapterCover;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Series.Commands.CreateSeries;
using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Application.Features.Workspaces.Commands.CreateWorkspace;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure;
using PanelForge.Infrastructure.Persistence;

if (args.Length == 0) { Console.Error.WriteLine("usage: <dir> [--apply]"); return 2; }
var dir = args[0];
var apply = args.Contains("--apply");
var manifest = JsonSerializer.Deserialize<ImportManifest>(
    await File.ReadAllTextAsync(Path.Combine(dir, "manifest.json")),
    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

var builder = Host.CreateApplicationBuilder();
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
using var host = builder.Build();
using var scope = host.Services.CreateScope();
var db = scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>();
var pageRepo = scope.ServiceProvider.GetRequiredService<IPageRepository>();
var storage = scope.ServiceProvider.GetRequiredService<IAssetStorage>();

var seriesId = manifest.SeriesId ?? await EnsureNewSeriesAsync(manifest.NewSeries
    ?? throw new InvalidOperationException("manifest cần seriesId hoặc newSeries"));
if (seriesId == Guid.Empty) return 0;
var series = await db.Series.Include(s => s.Workspace).FirstOrDefaultAsync(s => s.Id == seriesId)
             ?? throw new InvalidOperationException($"Không thấy bộ truyện {seriesId}");
var workspaceId = series.WorkspaceId;
var ownerId = series.Workspace.OwnerId;
var artistId = await db.WorkspaceMembers.Where(m => m.WorkspaceId == workspaceId && m.Role == WorkspaceRole.Artist)
    .Select(m => (Guid?)m.UserId).FirstOrDefaultAsync() ?? ownerId;
var finalStageId = await db.PipelineStages.Where(p => p.PipelineDefinitionId == series.PipelineDefinitionId)
    .OrderByDescending(p => p.StageOrder).Select(p => p.Id).FirstAsync();
// Ảnh bản dịch (chữ đã vẽ sẵn) gắn ở stage đầu để FinalArtwork vẫn chọn ảnh gốc; ấn bản dịch đọc ảnh qua snapshot riêng.
var firstStageId = await db.PipelineStages.Where(p => p.PipelineDefinitionId == series.PipelineDefinitionId)
    .OrderBy(p => p.StageOrder).Select(p => p.Id).FirstAsync();
var existing = await db.Chapters.Where(c => c.SeriesId == series.Id).Select(c => c.ChapterNumber).ToListAsync();
var releaseLangs = series.ReleaseLanguages ?? [series.OriginalLanguage];

Console.WriteLine($"Series '{series.Title}' ws={workspaceId} owner={ownerId} artist={artistId} finalStage={finalStageId}");
if (manifest.SeriesId is not null && manifest.SeriesCover is { } seriesCoverFile)
{
    Console.WriteLine($"Bìa bộ truyện: {seriesCoverFile}");
    if (apply)
        Unwrap(await scope.ServiceProvider.GetRequiredService<MediatR.ISender>().Send(new SetSeriesCoverCommand(series.Id, ownerId,
            await File.ReadAllBytesAsync(Path.Combine(dir, seriesCoverFile)))));
}
Console.WriteLine($"Chương đã có: {string.Join(", ", existing)}; ngôn ngữ: {string.Join(",", releaseLangs)}; apply={apply}");

foreach (var ch in manifest.Chapters.OrderBy(c => c.Number))
{
    if (existing.Contains(ch.Number)) { Console.WriteLine($"- Chương {ch.Number}: đã có, bỏ qua"); continue; }
    var translated = ch.Pages.SelectMany(p => p.Translations?.Keys ?? Enumerable.Empty<string>()).Distinct().ToList();
    Console.WriteLine($"- Chương {ch.Number} '{ch.Title}': {ch.Pages.Count} trang, bìa={ch.Cover ?? "-"}, bản dịch={string.Join(",", translated)}");
    if (translated.Except(releaseLangs).FirstOrDefault() is { } badLang)
        throw new InvalidOperationException($"Ngôn ngữ {badLang} không nằm trong ngôn ngữ phát hành của bộ truyện");
    if (ch.Pages.Any(p => translated.Any(l => p.Translations is null || !p.Translations.ContainsKey(l))))
        throw new InvalidOperationException($"Chương {ch.Number}: bản dịch phải có đủ mọi trang");
    if (!apply) continue;

    var chapter = Chapter.Create(series.Id, ch.Number, ch.Title);
    chapter.CreatedBy = ownerId.ToString();
    chapter.SubmitScript(ownerId);
    chapter.StartProduction(ownerId, null);
    chapter.Approve();
    chapter.HandOff(ownerId);
    chapter.Publish(DateTime.UtcNow);
    if (ch.Cover is { } coverFile)
    {
        var cover = await File.ReadAllBytesAsync(Path.Combine(dir, coverFile));
        var coverSha = Sha256(cover);
        await Reserve(SetChapterCoverCommandHandler.StorageKey(chapter.Id, coverSha), cover.Length);
        await storage.SaveAsync(SetChapterCoverCommandHandler.StorageKey(chapter.Id, coverSha), cover,
            new AssetObjectInfo("image/jpeg", new Dictionary<string, string> { ["kind"] = "chapter-cover" }));
        chapter.SetCover(coverSha);
    }
    db.Chapters.Add(chapter);

    // BR-34: ấn bản gốc và ấn bản có ảnh dịch được duyệt (ghim snapshot) rồi phát hành, cùng giá;
    // các ngôn ngữ phát hành còn lại để Draft như khi tạo chương
    var price = ch.PriceVnd ?? manifest.PriceVnd;
    var editions = new Dictionary<string, ChapterEdition>();
    foreach (var lang in releaseLangs)
    {
        var edition = ChapterEdition.Create(chapter.Id, lang);
        edition.CreatedBy = ownerId.ToString();
        if (lang == series.OriginalLanguage || translated.Contains(lang))
        {
            edition.SetMonetization(price > 0, price, manifest.FreePreviewPages, ownerId);
            editions[lang] = edition;
        }
        db.ChapterEditions.Add(edition);
    }
    await db.SaveChangesAsync();

    var snapPages = editions.Keys.ToDictionary(l => l, _ => new List<SnapshotPage>());
    foreach (var p in ch.Pages)
    {
        var page = Page.CreateNew(chapter.Id, p.Number, LayoutFormat.StandardPage, p.Width, p.Height, 300);
        await pageRepo.SaveAsync(page);
        db.Pages.Add(page);

        var files = new Dictionary<string, string> { [series.OriginalLanguage] = p.File };
        foreach (var (lang, file) in p.Translations ?? []) files[lang] = file;
        foreach (var (lang, file) in files)
        {
            var bytes = await File.ReadAllBytesAsync(Path.Combine(dir, file));
            var sha = Sha256(bytes);
            var asset = await db.Assets.FirstOrDefaultAsync(a => a.WorkspaceId == workspaceId && a.Sha256 == sha);
            if (asset is null)
            {
                asset = Asset.Create(workspaceId, sha, bytes.Length, p.ContentType);
                await Reserve(asset.StorageKey, bytes.Length);
                await storage.SaveAsync(asset.StorageKey, bytes,
                    new AssetObjectInfo(p.ContentType, new Dictionary<string, string> { ["kind"] = "artwork" }));
                db.Assets.Add(asset);
            }
            var reference = AssetReference.Create(asset.Id, workspaceId, chapter.Id, page.Id,
                lang == series.OriginalLanguage ? finalStageId : firstStageId, 1,
                "ARTWORK_LAYER", Path.GetFileName(file), artistId);
            db.AssetReferences.Add(reference);
            snapPages[lang].Add(new SnapshotPage(page.Id, p.Number, -1, reference.Id, sha, null, p.Width, p.Height));
        }
    }
    await db.SaveChangesAsync();

    var snapshotNumber = 0;
    foreach (var (lang, edition) in editions)
    {
        var json = AiJson.Serialize(new SnapshotManifest(chapter.Id, chapter.VersionVector, snapPages[lang], null, [], []));
        var snapshot = ChapterSnapshot.Create(chapter.Id, ++snapshotNumber, chapter.VersionVector, ownerId, json,
            Sha256(System.Text.Encoding.UTF8.GetBytes(json)), lang);
        db.ChapterSnapshots.Add(snapshot);
        edition.Approve(snapshot.Id, ownerId);
        edition.Publish();
    }
    await db.SaveChangesAsync();
    Console.WriteLine($"  -> chapter {chapter.Id} đã nạp");
}
return 0;

// Studio và bộ truyện mới đi qua đúng handler của API (BR-22: chủ Studio là Producer; UC-03: Producer tạo Series).
// Chạy lại thì dùng lại Studio/bộ truyện cùng tên của chủ đó. Chạy thử (không --apply) trả Guid.Empty.
async Task<Guid> EnsureNewSeriesAsync(NewSeriesSpec spec)
{
    var mediator = scope.ServiceProvider.GetRequiredService<MediatR.ISender>();
    var owner = await db.Users.FirstAsync(u => u.Id == spec.OwnerUserId);
    var ws = await db.StudioWorkspaces.FirstOrDefaultAsync(w => w.OwnerId == owner.Id && w.Name == spec.StudioName);
    var existingSeries = ws is null ? null
        : await db.Series.FirstOrDefaultAsync(s => s.WorkspaceId == ws.Id && s.Title == spec.Title);
    Console.WriteLine($"Studio '{spec.StudioName}' của {owner.FullName}: {(ws is null ? "tạo mới" : "đã có")}; " +
                      $"bộ truyện '{spec.Title}': {(existingSeries is null ? "tạo mới" : "đã có")}");
    if (existingSeries is not null) return existingSeries.Id;
    if (!apply) return Guid.Empty;

    var wsId = ws?.Id ?? Unwrap(await mediator.Send(new CreateWorkspaceCommand(owner.Id, spec.StudioName))).Id;
    var created = Unwrap(await mediator.Send(new CreateSeriesCommand(wsId, owner.Id, spec.Title, spec.Format,
        Synopsis: spec.Synopsis, Genre: spec.Genre, ColorMode: SeriesColorMode.FullColor)));
    if (spec.Cover is { } coverFile)
        Unwrap(await mediator.Send(new SetSeriesCoverCommand(created.Id, owner.Id,
            await File.ReadAllBytesAsync(Path.Combine(dir, coverFile)))));
    Console.WriteLine($"  -> studio {wsId}, series {created.Id}");
    return created.Id;
}

static T Unwrap<T>(PanelForge.Application.Common.Result<T> result) =>
    result.IsSuccess ? result.Value! : throw new InvalidOperationException(result.ErrorMessage);

// Tính dung lượng vào hạn mức Studio như khi tải ảnh qua API; vượt hạn mức thì dừng, không ghi ảnh.
async Task Reserve(string key, long bytes)
{
    await using (var stored = await storage.OpenReadAsync(key)) { if (stored is not null) return; }
    var workspace = await db.StudioWorkspaces.FirstAsync(w => w.Id == workspaceId);
    if (!workspace.TryReserveStorage(bytes))
        throw new InvalidOperationException($"Studio vượt hạn mức lưu trữ khi thêm {key}");
}

static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

sealed record ImportManifest(Guid? SeriesId, NewSeriesSpec? NewSeries, decimal PriceVnd, int FreePreviewPages, List<ImportChapter> Chapters,
    string? SeriesCover = null);
sealed record NewSeriesSpec(Guid OwnerUserId, string StudioName, string Title, string Format, string? Synopsis, string? Genre, string? Cover);
sealed record ImportChapter(decimal Number, string Title, string? Cover, List<ImportPage> Pages, decimal? PriceVnd = null);
sealed record ImportPage(int Number, string File, int Width, int Height, string ContentType,
    Dictionary<string, string>? Translations = null);
