using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.Bible.Commands.UploadBibleReferenceImage;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Enums;

namespace PanelForge.UnitTests.Integration.Http.Api;

[Collection(ApiTestCollection.Name)]
public sealed class BibleApiTests(ApiTestSuiteFixture fx)
{
    private async Task<(Guid SeriesId, Guid EntryId, Guid RevisionId, Guid? ConceptEventId)> SeedBibleRevisionAsync(
        Action<BibleEntryRevision>? configureRevision = null,
        bool allowSoloCreatorReview = false)
    {
        Guid entryId = Guid.Empty;
        Guid revisionId = Guid.Empty;
        Guid? conceptEventId = null;

        var (_, series) = await fx.SeedStudioAndSeriesAsync(extra: (db, studio, s) =>
        {
            if (allowSoloCreatorReview)
                s.SetAllowSoloCreatorReview(true);

            var bible = SeriesBible.Create(s.Id, studio.Id, "Series Bible");
            var entry = bible.AddEntry(BibleEntryCategory.Character, "HERO", "Kaito", "Nhân vật chính manga đen trắng");
            var rev = entry.AddRevision("v1", "{}", "hash-hero-v1", authorId: fx.Writer.Id, stageName: "Mặc định", isInitialVersion: true);

            db.SeriesBibles.Add(bible);
            db.BibleEntries.Add(entry);
            db.BibleEntryRevisions.Add(rev);

            entryId = entry.Id;
            revisionId = rev.Id;
        });

        if (configureRevision is not null)
        {
            conceptEventId = await fx.WithDbAsync(async db =>
            {
                var rev = await db.BibleEntryRevisions.Include(r => r.Events).SingleAsync(r => r.Id == revisionId);
                configureRevision(rev);
                // Lưu event trước rồi cập nhật FK current_concept_event_id nếu có vòng FK
                await db.SaveChangesAsync();
                return rev.CurrentConceptEventId;
            });
        }

        return (series.Id, entryId, revisionId, conceptEventId);
    }

    [Fact]
    public async Task TC_F03_06_EditorLockOwnSubmittedConcept_Returns403BR06_AndStaysUnlocked()
    {
        // Editor là người đã nộp concept (four-eyes review, AllowSoloCreatorReview = false)
        var (seriesId, entryId, revisionId, conceptEventId) = await SeedBibleRevisionAsync(
            rev => rev.SubmitConcept(fx.Editor.Id, "/assets/concept-self.png", "v1"),
            allowSoloCreatorReview: false);

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/confirm",
            new ConfirmBibleRevisionRequest(conceptEventId));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().Contain("không tự khoá Canon được");

        var rev = await fx.WithDbAsync(db => db.BibleEntryRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId));
        rev.IsLocked.Should().BeFalse();
        rev.ReviewStatus.Should().Be(BibleRevisionStatus.ConceptSubmitted);
    }

    [Fact]
    public async Task TC_F03_07_ProducerLockCanon_Returns403_AndRevisionUnchanged()
    {
        var (seriesId, entryId, revisionId, conceptEventId) = await SeedBibleRevisionAsync(
            rev => rev.SubmitConcept(fx.Artist.Id, "/assets/concept-1.png", "v1"));

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/confirm",
            new ConfirmBibleRevisionRequest(conceptEventId));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var rev = await fx.WithDbAsync(db => db.BibleEntryRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId));
        rev.IsLocked.Should().BeFalse();
        rev.ReviewStatus.Should().Be(BibleRevisionStatus.ConceptSubmitted);
    }

    [Fact]
    public async Task TC_TR01_ArtistSubmitsConceptFromBibleAssets_MovesDraftToConceptSubmitted_WithServerSha()
    {
        var (seriesId, entryId, revisionId, _) = await SeedBibleRevisionAsync();

        // Upload ảnh thật vào kho series bible assets để server tính SHA256
        using var form = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(ApiTestSuiteFixture.MinimalPngBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "file", "concept-v1.png");

        var uploadRes = await fx.ArtistClient.PostAsync($"/api/series/{seriesId}/bible/assets", form);
        uploadRes.StatusCode.Should().Be(HttpStatusCode.Created);
        var uploaded = await ApiTestSuiteFixture.ReadJsonAsync<BibleReferenceImageDto>(uploadRes);
        uploaded.Should().NotBeNull();
        uploaded!.Sha256.Should().HaveLength(64);

        // Gửi kèm client SHA giả — server phải ghi SHA thật phía server
        var submitRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ArtistClient,
            $"/api/series/{seriesId}/bible/entries/{entryId}/concept",
            new SubmitConceptArtRequest(
                ReferenceImageUrl: uploaded.Url,
                AssetSha256: "sha-gia-client-gui-len",
                Summary: "Nộp bản thiết kế đầu tiên"));

        submitRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await ApiTestSuiteFixture.ReadJsonAsync<BibleEntryRevisionDto>(submitRes);
        dto!.ReviewStatus.Should().Be(BibleRevisionStatus.ConceptSubmitted);

        var rev = await fx.WithDbAsync(db =>
            db.BibleEntryRevisions.AsNoTracking().Include(r => r.Events).SingleAsync(r => r.Id == revisionId));
        rev.ReviewStatus.Should().Be(BibleRevisionStatus.ConceptSubmitted);
        var evt = rev.Events.Should().ContainSingle(e => e.Type == BibleRevisionEventType.ConceptSubmitted).Subject;
        evt.ConceptVersionNumber.Should().Be(1);
        evt.AssetSha256.Should().Be(uploaded.Sha256);
    }

    [Fact]
    public async Task TC_TR02_WriterEndorsesConcept_StoresFlagAndClearsOnResubmitAndRework()
    {
        var (seriesId, entryId, revisionId, _) = await SeedBibleRevisionAsync(
            rev => rev.SubmitConcept(fx.Artist.Id, "https://assets.local/kaito-v1.png", "v1"));

        // Writer endorse concept v1
        var endorseRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seriesId}/bible/revisions/{revisionId}/endorse",
            new EndorseBibleRevisionRequest(true));

        endorseRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var endorsed = await ApiTestSuiteFixture.ReadJsonAsync<BibleEntryRevisionDto>(endorseRes);
        endorsed!.ReviewStatus.Should().Be(BibleRevisionStatus.ConceptSubmitted);
        endorsed.WriterEndorsement.Should().NotBeNull();
        endorsed.WriterEndorsement!.Endorsed.Should().BeTrue();
        endorsed.WriterEndorsement.EndorsedByName.Should().Be(fx.Writer.FullName);
        endorsed.WriterEndorsement.ConceptVersion.Should().Be(1);

        var revAfterEndorse = await fx.WithDbAsync(db => db.BibleEntryRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId));
        revAfterEndorse.ReviewStatus.Should().Be(BibleRevisionStatus.ConceptSubmitted);
        revAfterEndorse.WriterEndorsedByUserId.Should().Be(fx.Writer.Id);
        revAfterEndorse.WriterEndorsedConceptVersion.Should().Be(1);

        // Artist resubmit v2 -> xóa endorsement cũ
        var resubmitRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ArtistClient,
            $"/api/series/{seriesId}/bible/entries/{entryId}/concept",
            new SubmitConceptArtRequest(ReferenceImageUrl: "https://assets.local/kaito-v2.png", Summary: "v2"));
        resubmitRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var revAfterResubmit = await fx.WithDbAsync(db => db.BibleEntryRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId));
        revAfterResubmit.WriterEndorsedAt.Should().BeNull();
        revAfterResubmit.WriterEndorsedByUserId.Should().BeNull();
        revAfterResubmit.WriterEndorsedConceptVersion.Should().BeNull();

        // Writer endorse lại v2 rồi yêu cầu rework -> cũng xóa endorsement
        var endorseV2Res = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seriesId}/bible/revisions/{revisionId}/endorse",
            new EndorseBibleRevisionRequest(true));
        endorseV2Res.StatusCode.Should().Be(HttpStatusCode.OK);

        var reworkRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/request-rework",
            new RequestReworkBibleRevisionRequest("Chỉnh lại dáng vai nhân vật"));
        reworkRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var revAfterRework = await fx.WithDbAsync(db => db.BibleEntryRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId));
        revAfterRework.ReviewStatus.Should().Be(BibleRevisionStatus.ReworkRequired);
        revAfterRework.WriterEndorsedAt.Should().BeNull();
    }

    [Fact]
    public async Task TC_TR04_WriterRequestsRework_MovesConceptSubmittedToReworkRequired()
    {
        var (seriesId, entryId, revisionId, _) = await SeedBibleRevisionAsync(
            rev => rev.SubmitConcept(fx.Artist.Id, "https://assets.local/hero-v1.png", "v1"));

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/request-rework",
            new RequestReworkBibleRevisionRequest("Writer yêu cầu chỉnh lại trang phục"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await ApiTestSuiteFixture.ReadJsonAsync<BibleEntryRevisionDto>(response);
        dto!.ReviewStatus.Should().Be(BibleRevisionStatus.ReworkRequired);

        var rev = await fx.WithDbAsync(db => db.BibleEntryRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId));
        rev.ReviewStatus.Should().Be(BibleRevisionStatus.ReworkRequired);
    }

    [Fact]
    public async Task TC_TR05_ArtistResubmitsAfterRework_MovesBackToConceptSubmitted_WithConceptVersion2()
    {
        var (seriesId, entryId, revisionId, _) = await SeedBibleRevisionAsync(rev =>
        {
            rev.SubmitConcept(fx.Artist.Id, "https://assets.local/akira-c1.png", "Bản 1");
            rev.RequestRework(fx.Writer.Id, "Vẽ lại đường nét áo khoác");
        });

        var before = await fx.WithDbAsync(db => db.BibleEntryRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId));

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ArtistClient,
            $"/api/series/{seriesId}/bible/entries/{entryId}/concept",
            new SubmitConceptArtRequest(ReferenceImageUrl: "https://assets.local/akira-c2.png", Summary: "Bản 2 sau sửa"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await ApiTestSuiteFixture.ReadJsonAsync<BibleEntryRevisionDto>(response);
        dto!.Id.Should().Be(before.Id);
        dto.VersionNumber.Should().Be(before.VersionNumber);
        dto.CurrentConceptVersionNumber.Should().Be(2);
        dto.ReviewStatus.Should().Be(BibleRevisionStatus.ConceptSubmitted);

        var after = await fx.WithDbAsync(db =>
            db.BibleEntryRevisions.AsNoTracking().Include(r => r.Events).SingleAsync(r => r.Id == revisionId));
        after.Id.Should().Be(before.Id);
        after.VersionNumber.Should().Be(before.VersionNumber);
        after.CurrentConceptVersionNumber.Should().Be(2);
        after.ReviewStatus.Should().Be(BibleRevisionStatus.ConceptSubmitted);
    }

    /// <summary>
    /// Master Spec V2.6 Q20 / BR-38 (3): xác nhận của Writer không chặn khoá; Editor khoá được bản ConceptSubmitted chưa có endorsement.
    /// Commitment Review 2 (BR-25 cũ: chỉ khoá bản WriterEndorsed) đã được sửa theo spec ngày 08/12/2026.
    /// </summary>
    [Fact]
    public async Task TC_TR06_EditorLocksConceptSubmittedWithoutWriterEndorsement_Returns200_EndorsementIsAdvisory()
    {
        var (seriesId, entryId, revisionId, conceptEventId) = await SeedBibleRevisionAsync(
            rev => rev.SubmitConcept(fx.Artist.Id, "https://assets.local/hero-unendorsed.png", "v1"));

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/confirm",
            new ConfirmBibleRevisionRequest(conceptEventId));

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var rev = await fx.WithDbAsync(db =>
            db.BibleEntryRevisions.AsNoTracking().Include(r => r.Events).SingleAsync(r => r.Id == revisionId));
        rev.IsWriterEndorsedForCurrentConcept.Should().BeFalse();
        rev.IsLocked.Should().BeTrue();
        rev.ReviewStatus.Should().Be(BibleRevisionStatus.CanonLocked);
        rev.LockedById.Should().Be(fx.Editor.Id);
        rev.Events.Should().ContainSingle(e => e.Type == BibleRevisionEventType.Locked);
    }

    [Fact]
    public async Task TC_TR07_LockReworkRequiredRevision_Returns409_AndLeavesUnchanged()
    {
        var (seriesId, entryId, revisionId, conceptEventId) = await SeedBibleRevisionAsync(rev =>
        {
            rev.SubmitConcept(fx.Artist.Id, "https://assets.local/hero-rework.png", "v1");
            rev.RequestRework(fx.Writer.Id, "Cần vẽ lại góc mặt");
        });

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/confirm",
            new ConfirmBibleRevisionRequest(conceptEventId));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("ConceptSubmitted");

        var rev = await fx.WithDbAsync(db =>
            db.BibleEntryRevisions.AsNoTracking().Include(r => r.Events).SingleAsync(r => r.Id == revisionId));
        rev.ReviewStatus.Should().Be(BibleRevisionStatus.ReworkRequired);
        rev.IsLocked.Should().BeFalse();
        rev.Events.Should().NotContain(e => e.Type == BibleRevisionEventType.Locked);
    }

    [Fact]
    public async Task TC_TR08_LockDraftRevision_Returns409_AndStaysUnlocked()
    {
        var (seriesId, entryId, revisionId, _) = await SeedBibleRevisionAsync();

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/confirm",
            new ConfirmBibleRevisionRequest(Guid.NewGuid()));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var rev = await fx.WithDbAsync(db => db.BibleEntryRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId));
        rev.IsLocked.Should().BeFalse();
        rev.ReviewStatus.Should().Be(BibleRevisionStatus.Draft);
    }

    [Fact]
    public async Task TC_TR09_ArtistSubmitsConceptOnCanonLockedRevision_Returns409_AndKeepsOriginalImage()
    {
        var (seriesId, entryId, revisionId, _) = await SeedBibleRevisionAsync(rev =>
        {
            rev.SubmitConcept(fx.Artist.Id, "/assets/concept-1.png", "v1");
            rev.Lock(fx.Editor.Id);
        });

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ArtistClient,
            $"/api/series/{seriesId}/bible/entries/{entryId}/concept",
            new SubmitConceptArtRequest(ReferenceImageUrl: "/assets/concept-2.png", Summary: "Thử ghi đè"));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var rev = await fx.WithDbAsync(db =>
            db.BibleEntryRevisions.AsNoTracking().Include(r => r.Events).SingleAsync(r => r.Id == revisionId));
        rev.ConceptImageUrl.Should().Be("/assets/concept-1.png");
        rev.Events.Single(e => e.Type == BibleRevisionEventType.Locked).ImageUrl.Should().Be("/assets/concept-1.png");
    }
}
