using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;

namespace PanelForge.UnitTests.Integration;

public class AiPageDraftMigrationPostgresTests
{
    private const string Previous = "20261211060340_RemoveTranslationRouteAndQuota";
    private const string Current = "20261218062348_AiPageDraftsAndTryLimit";

    [Fact]
    public async Task UpDownUp_PreservesLegacyAndWholePageDraftsAndEnforcesTargets()
    {
        var name = $"pf_it_drafts_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(PostgresTestConnection.Admin);
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
        await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(PostgresTestConnection.ForDatabase(name)) { Pooling = false };
            var options = new DbContextOptionsBuilder<PanelForgeDbContext>().UseNpgsql(connection.ConnectionString).Options;
            await using var db = new PanelForgeDbContext(options);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(Previous);
            var panelDraftId = Guid.NewGuid();
            var bibleDraftId = Guid.NewGuid();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO ai_image_drafts (id, workspace_id, series_id, chapter_id, page_id, panel_id, bible_entry_id,
                    tool, purpose, background_only, status, requested_by_user_id, prompt, prompt_template,
                    bible_revision_ids_json, reference_entry_ids_json, provider, model, created_at)
                VALUES
                    ({panelDraftId}, gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(),
                     gen_random_uuid(), NULL, 'TextToImage', 'Draft', false, 'Queued', gen_random_uuid(),
                     'panel', 'template', '[]', '[]', 'provider', 'model', now()),
                    ({bibleDraftId}, gen_random_uuid(), gen_random_uuid(), NULL, NULL, NULL, gen_random_uuid(),
                     'TextToImage', 'Draft', false, 'Queued', gen_random_uuid(),
                     'bible', 'template', '[]', '[]', 'provider', 'model', now())
                """);
            await migrator.MigrateAsync(Current);
            var legacy = await db.AiImageDrafts.AsNoTracking().ToDictionaryAsync(d => d.Id);
            legacy[panelDraftId].Kind.Should().Be(AiImageDraftKind.Panel);
            legacy[bibleDraftId].Kind.Should().Be(AiImageDraftKind.Bible);
            foreach (var draft in legacy.Values)
            {
                draft.CountsTowardTryLimit.Should().BeFalse();
                draft.ReservedTokens.Should().Be(0);
                draft.ReservationSettled.Should().BeTrue();
                draft.InputSourceReferenceIdsJson.Should().Be("[]");
            }

            var user = User.Create("draft.it@panelforge.local", "Artist");
            var studio = StudioWorkspace.Create("Studio", user.Id);
            var series = Series.Create(studio.Id, "Title", ReadingDirection.RightToLeft);
            var chapter = Chapter.Create(series.Id, 1m, "Chapter");
            var page = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
            var panel = Panel.Create(page.Id, 1, 1);
            var asset = Asset.Create(studio.Id, new string('a', 64), 50, "image/png");
            var stage = Guid.NewGuid();
            var basis = AssetReference.Create(asset.Id, studio.Id, chapter.Id, page.Id, stage, 1, null, "base.png", user.Id);
            var full = AiImageDraft.CreateForPage(studio.Id, series.Id, chapter.Id, page.Id, stage, AiImageTool.TextToImage,
                user.Id, null, "page", "template", "[]", "[]", null, null, "provider", "model", "{}", "hash");
            full.HoldReservation(500);
            var patch = AiImageDraft.CreateForPatch(studio.Id, series.Id, chapter.Id, page.Id, stage, basis.Id, panel.Id,
                AiImageTool.TextToImage, user.Id, null, "patch", "template", "[]", "[]", null, null, "provider", "model",
                "{}", "hash");
            patch.Start(null);
            patch.MarkReady(asset.Id, asset.Sha256, "provider", "model",
                new([new("FRAME", "outside", panel.Id)], []), "{}");
            db.AddRange(user, studio, series, chapter, page, panel, asset, basis, full, patch);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            (await db.Series.AsNoTracking().SingleAsync(s => s.Id == series.Id)).AiTriesPerPageStage.Should().Be(5);

            async Task Reject(FormattableString sql, string constraint)
            {
                var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(sql));
                error.ConstraintName.Should().Be(constraint);
            }
            const string kind = "ck_ai_image_drafts_kind";
            const string target = "ck_ai_image_drafts_target";
            await Reject($"UPDATE ai_image_drafts SET chapter_id = NULL WHERE id = {full.Id}", target);
            await Reject($"UPDATE ai_image_drafts SET kind = 1 WHERE id = {panelDraftId}", kind);
            await Reject($"UPDATE ai_image_drafts SET kind = 0 WHERE id = {bibleDraftId}", kind);
            await Reject($"UPDATE ai_image_drafts SET kind = 99 WHERE id = {full.Id}", kind);
            await Reject($"UPDATE ai_image_drafts SET base_reference_id = {basis.Id} WHERE id = {full.Id}", kind);
            await Reject($"UPDATE ai_image_drafts SET patch_panel_id = {panel.Id} WHERE id = {full.Id}", kind);
            await Reject($"UPDATE ai_image_drafts SET base_reference_id = NULL WHERE id = {patch.Id}", kind);
            await Reject($"UPDATE ai_image_drafts SET patch_panel_id = NULL WHERE id = {patch.Id}", kind);
            await Reject($"UPDATE ai_image_drafts SET base_reference_id = {Guid.NewGuid()} WHERE id = {patch.Id}",
                "FK_ai_image_drafts_asset_references_base_reference_id");
            await Reject($"UPDATE ai_image_drafts SET patch_panel_id = {Guid.NewGuid()} WHERE id = {patch.Id}",
                "FK_ai_image_drafts_panels_patch_panel_id");
            await Reject($"UPDATE series SET ai_tries_per_page_stage = 51 WHERE id = {series.Id}",
                "ck_series_ai_tries_per_page_stage");

            await migrator.MigrateAsync(Previous);
            await Reject($"UPDATE ai_image_drafts SET panel_id = NULL WHERE id = {panelDraftId}", target);
            await migrator.MigrateAsync(Current);
            var restored = await db.AiImageDrafts.AsNoTracking().ToDictionaryAsync(d => d.Id);
            restored.Keys.Should().Contain([panelDraftId, bibleDraftId, full.Id, patch.Id]);
            restored[full.Id].Kind.Should().Be(AiImageDraftKind.Page);
            restored[full.Id].CountsTowardTryLimit.Should().BeTrue();
            restored[full.Id].ReservationSettled.Should().BeFalse();
            restored[full.Id].TakeReservation().Should().Be(500);
            restored[patch.Id].Kind.Should().Be(AiImageDraftKind.Patch);
            restored[patch.Id].BaseReferenceId.Should().Be(basis.Id);
            restored[patch.Id].PatchPanelId.Should().Be(panel.Id);
            restored[patch.Id].CheckResult!.BlockingErrors.Single().PanelId.Should().Be(panel.Id);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
