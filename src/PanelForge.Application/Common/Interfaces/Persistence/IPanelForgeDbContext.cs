using Microsoft.EntityFrameworkCore;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Publishing;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.MasterData;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Payments;

namespace PanelForge.Application.Common.Interfaces.Persistence;

public interface IPanelForgeDbContext
{
    DbSet<User> Users { get; }
    DbSet<StudioWorkspace> StudioWorkspaces { get; }
    DbSet<StudioHoliday> StudioHolidays { get; }
    DbSet<WorkspaceMember> WorkspaceMembers { get; }
    DbSet<UserRememberedDevice> UserRememberedDevices { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<WorkspaceAiConfig> WorkspaceAiConfigs { get; }
    DbSet<StudioResourcePool> StudioResourcePools { get; }
    DbSet<QuotaPolicy> QuotaPolicies { get; }
    DbSet<QuotaIncreaseRequest> QuotaIncreaseRequests { get; }
    DbSet<UploadLimitPolicy> UploadLimitPolicies { get; }
    DbSet<AiProviderCredential> AiProviderCredentials { get; }
    DbSet<AiRoute> AiRoutes { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<AiUsageRecord> AiUsageRecords { get; }
    DbSet<AiWorkflowRun> AiWorkflowRuns { get; }
    DbSet<AiAgentStep> AiAgentSteps { get; }
    DbSet<AiSuggestion> AiSuggestions { get; }
    DbSet<AiImageDraft> AiImageDrafts { get; }
    DbSet<AiImageDraftDownload> AiImageDraftDownloads { get; }
    DbSet<AiPageReview> AiPageReviews { get; }
    DbSet<AiChapterSubmission> AiChapterSubmissions { get; }
    DbSet<AiSuggestionDecision> AiSuggestionDecisions { get; }
    DbSet<ContentRevision> ContentRevisions { get; }
    DbSet<ChapterSnapshot> ChapterSnapshots { get; }
    DbSet<ChapterEdition> ChapterEditions { get; }
    DbSet<PageTranslationReview> PageTranslationReviews { get; }
    DbSet<EditionBalloonChangeRequest> EditionBalloonChangeRequests { get; }
    DbSet<SeriesLocalization> SeriesLocalizations { get; }

    // Master Data
    DbSet<ElementTypeMasterData> ElementTypes { get; }
    DbSet<ExportPreset> ExportPresets { get; }
    DbSet<PipelineTemplate> PipelineTemplates { get; }
    DbSet<PipelineTemplateStage> PipelineTemplateStages { get; }

    DbSet<Series> Series { get; }
    DbSet<SeriesMember> SeriesMembers { get; }
    DbSet<SeriesWorkSlot> SeriesWorkSlots { get; }
    DbSet<SeriesBible> SeriesBibles { get; }
    DbSet<BibleEntry> BibleEntries { get; }
    DbSet<BibleEntryRevision> BibleEntryRevisions { get; }
    DbSet<BibleRevisionEvent> BibleRevisionEvents { get; }
    DbSet<ChapterBibleBinding> ChapterBibleBindings { get; }
    DbSet<PanelBibleVariant> PanelBibleVariants { get; }
    DbSet<BibleConceptComment> BibleConceptComments { get; }
    DbSet<BibleGlossaryTerm> BibleGlossaryTerms { get; }
    DbSet<PipelineDefinition> PipelineDefinitions { get; }
    DbSet<PipelineStage> PipelineStages { get; }
    DbSet<StageTransition> StageTransitions { get; }
    DbSet<StageTask> StageTasks { get; }
    DbSet<StageTaskLot> StageTaskLots { get; }
    DbSet<StageTaskSubmission> StageTaskSubmissions { get; }
    DbSet<AttentionItem> AttentionItems { get; }
    DbSet<AttentionDigestEntry> AttentionDigestEntries { get; }
    Task<bool> TrySaveAttentionAsync(AttentionItem item, IReadOnlyList<Notification> notifications,
        IReadOnlyList<AttentionDigestEntry> digestEntries, CancellationToken ct);
    DbSet<Notification> Notifications { get; }
    DbSet<ReaderNotificationPreference> ReaderNotificationPreferences { get; }
    DbSet<PushDevice> PushDevices { get; }
    DbSet<ChangeRequest> ChangeRequests { get; }
    DbSet<ConsistencyFinding> ConsistencyFindings { get; }
    DbSet<PanelForge.Domain.Entities.Preview.PreviewLink> PreviewLinks { get; }
    DbSet<ExportJob> ExportJobs { get; }
    DbSet<PanelForge.Domain.Entities.Preview.PreviewLinkAccessLog> PreviewLinkAccessLogs { get; }
    DbSet<PanelForge.Domain.Entities.Preview.PreviewFeedback> PreviewFeedback { get; }
    DbSet<PanelForge.Domain.Entities.Preview.PageComment> PageComments { get; }
    DbSet<Asset> Assets { get; }
    DbSet<AssetReference> AssetReferences { get; }
    DbSet<AssetAccessLog> AssetAccessLogs { get; }
    DbSet<Chapter> Chapters { get; }
    DbSet<ChapterReview> ChapterReviews { get; }
    DbSet<ScriptLine> ScriptLines { get; }
    DbSet<ScriptComment> ScriptComments { get; }
    DbSet<ScriptVersion> ScriptVersions { get; }
    DbSet<SubmittedScriptManifest> SubmittedScriptManifests { get; }
    DbSet<ChapterScriptWorkingCopy> ChapterScriptWorkingCopies { get; }
    DbSet<Page> Pages { get; }
    DbSet<Panel> Panels { get; }
    DbSet<FrameTemplate> FrameTemplates { get; }
    DbSet<ScriptLineBibleLink> ScriptLineBibleLinks { get; }

    // Payments & Monetization
    DbSet<ReaderWallet> ReaderWallets { get; }
    DbSet<PaymentTransaction> PaymentTransactions { get; }
    DbSet<PaymentException> PaymentExceptions { get; }
    DbSet<SepayReconciliationDay> SepayReconciliationDays { get; }
    DbSet<PlatformBankAccount> PlatformBankAccounts { get; }
    DbSet<StorageUsageSnapshot> StorageUsageSnapshots { get; }
    DbSet<PanelForge.Domain.Entities.Platform.PlatformEmailSettings> PlatformEmailSettings { get; }
    DbSet<PanelForge.Domain.Entities.Platform.PlatformEmailTemplate> PlatformEmailTemplates { get; }
    DbSet<PanelForge.Domain.Entities.Platform.EmailDeliveryLog> EmailDeliveryLogs { get; }
    DbSet<StudioPlan> StudioPlans { get; }
    DbSet<StudioResourcePrice> StudioResourcePrices { get; }
    DbSet<ChapterEntitlement> ChapterEntitlements { get; }
    DbSet<PanelForge.Domain.Entities.Content.SeriesRating> SeriesRatings { get; }
    DbSet<PanelForge.Domain.Entities.Content.ChapterView> ChapterViews { get; }
    DbSet<PanelForge.Domain.Entities.Content.ChapterReadSession> ChapterReadSessions { get; }
    DbSet<PanelForge.Domain.Entities.Content.ChapterReadershipMetric> ChapterReadershipMetrics { get; }
    DbSet<PanelForge.Domain.Entities.Content.ChapterRating> ChapterRatings { get; }
    DbSet<PanelForge.Domain.Entities.Content.ReaderLibraryItem> ReaderLibraryItems { get; }
    DbSet<PanelForge.Domain.Entities.Content.PageKeepOutZones> PageKeepOutZones { get; }
    DbSet<PanelForge.Domain.Entities.Content.ReaderReadingProgress> ReaderReadingProgress { get; }
    DbSet<PanelForge.Domain.Entities.Story.StoryArc> StoryArcs { get; }
    DbSet<PanelForge.Domain.Entities.Story.ChapterSummary> ChapterSummaries { get; }
    DbSet<PanelForge.Domain.Entities.Story.StoryFact> StoryFacts { get; }
    DbSet<PanelForge.Domain.Entities.Story.StoryRevision> StoryRevisions { get; }
    DbSet<PanelForge.Domain.Entities.Story.StoryComment> StoryComments { get; }
    DbSet<PanelForge.Domain.Entities.Collaboration.SeriesCollaboration> SeriesCollaborations { get; }
    DbSet<PanelForge.Domain.Entities.Story.StoryArcChapter> StoryArcChapters { get; }
    DbSet<PanelForge.Domain.Entities.Story.PlotThread> PlotThreads { get; }
    DbSet<PanelForge.Domain.Entities.Story.PlotThreadBeat> PlotThreadBeats { get; }
    DbSet<PanelForge.Domain.Entities.Story.PlotThreadEntryLink> PlotThreadEntryLinks { get; }

    /// <summary>SELECT ... FOR UPDATE dòng Chapter; chỉ có tác dụng bên trong IUnitOfWork.ExecuteInTransactionAsync.</summary>
    Task LockChapterAsync(Guid chapterId, CancellationToken cancellationToken = default);
    /// <summary>Khoá dòng nháp trong giao dịch và tải lại trạng thái sau khi chờ khoá.</summary>
    Task LockAiImageDraftAsync(AiImageDraft draft, CancellationToken cancellationToken = default);
    Task LockWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    /// <summary>Xếp hàng các thao tác trên phiên đăng nhập của một user (xoay vòng token ↔ thu hồi). Cần transaction như LockChapterAsync.</summary>
    Task LockUserAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Hoàn tác mọi thay đổi đang track (dùng cho dry-run: chạy logic ghi rồi bỏ, không lưu).</summary>
    void DiscardChanges();
}
