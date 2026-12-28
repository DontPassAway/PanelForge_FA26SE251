using System.Text.RegularExpressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Common;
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
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence;

public sealed partial class PanelForgeDbContext : DbContext, IPanelForgeDbContext
{
    private readonly ICurrentUserService? _currentUser;
    private readonly INotificationSignal? _notificationSignal;
    private readonly ChapterChangeBatch? _chapterChanges;

    // Người nhận thông báo đã lưu nhưng chưa báo realtime: chờ transaction commit (NotificationSignalInterceptor)
    private readonly HashSet<Guid> _unsignaledRecipients = [];

    /// <param name="currentUser">Null khi chạy ngoài HTTP request (design-time, migration, seeder).</param>
    /// <param name="notificationSignal">Null khi không có SignalR (design-time, test): client vẫn polling.</param>
    public PanelForgeDbContext(
        DbContextOptions<PanelForgeDbContext> options,
        ICurrentUserService? currentUser = null,
        INotificationSignal? notificationSignal = null,
        ChapterChangeBatch? chapterChanges = null)
        : base(options)
    {
        _currentUser = currentUser;
        _notificationSignal = notificationSignal;
        _chapterChanges = chapterChanges;
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<StudioWorkspace> StudioWorkspaces => Set<StudioWorkspace>();
    public DbSet<StudioHoliday> StudioHolidays => Set<StudioHoliday>();
    public DbSet<WorkspaceMember> WorkspaceMembers => Set<WorkspaceMember>();
    public DbSet<UserRememberedDevice> UserRememberedDevices => Set<UserRememberedDevice>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<WorkspaceAiConfig> WorkspaceAiConfigs => Set<WorkspaceAiConfig>();
    public DbSet<StudioResourcePool> StudioResourcePools => Set<StudioResourcePool>();
    public DbSet<QuotaPolicy> QuotaPolicies => Set<QuotaPolicy>();
    public DbSet<QuotaIncreaseRequest> QuotaIncreaseRequests => Set<QuotaIncreaseRequest>();
    public DbSet<UploadLimitPolicy> UploadLimitPolicies => Set<UploadLimitPolicy>();
    public DbSet<AiProviderCredential> AiProviderCredentials => Set<AiProviderCredential>();
    public DbSet<AiRoute> AiRoutes => Set<AiRoute>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<AiUsageRecord> AiUsageRecords => Set<AiUsageRecord>();
    public DbSet<AiWorkflowRun> AiWorkflowRuns => Set<AiWorkflowRun>();
    public DbSet<AiAgentStep> AiAgentSteps => Set<AiAgentStep>();
    public DbSet<AiSuggestion> AiSuggestions => Set<AiSuggestion>();
    public DbSet<AiImageDraft> AiImageDrafts => Set<AiImageDraft>();
    public DbSet<AiImageDraftDownload> AiImageDraftDownloads => Set<AiImageDraftDownload>();
    public DbSet<AiPageReview> AiPageReviews => Set<AiPageReview>();
    public DbSet<AiChapterSubmission> AiChapterSubmissions => Set<AiChapterSubmission>();
    public DbSet<AiSuggestionDecision> AiSuggestionDecisions => Set<AiSuggestionDecision>();
    public DbSet<ContentRevision> ContentRevisions => Set<ContentRevision>();
    public DbSet<ChapterSnapshot> ChapterSnapshots => Set<ChapterSnapshot>();
    public DbSet<ChapterEdition> ChapterEditions => Set<ChapterEdition>();
    public DbSet<PageTranslationReview> PageTranslationReviews => Set<PageTranslationReview>();
    public DbSet<EditionBalloonChangeRequest> EditionBalloonChangeRequests => Set<EditionBalloonChangeRequest>();
    public DbSet<SeriesLocalization> SeriesLocalizations => Set<SeriesLocalization>();

    // Master Data
    public DbSet<ElementTypeMasterData> ElementTypes => Set<ElementTypeMasterData>();
    public DbSet<ExportPreset> ExportPresets => Set<ExportPreset>();
    public DbSet<PipelineTemplate> PipelineTemplates => Set<PipelineTemplate>();
    public DbSet<PipelineTemplateStage> PipelineTemplateStages => Set<PipelineTemplateStage>();

    public DbSet<Series> Series => Set<Series>();
    public DbSet<SeriesMember> SeriesMembers => Set<SeriesMember>();
    public DbSet<SeriesWorkSlot> SeriesWorkSlots => Set<SeriesWorkSlot>();
    public DbSet<SeriesBible> SeriesBibles => Set<SeriesBible>();
    public DbSet<BibleEntry> BibleEntries => Set<BibleEntry>();
    public DbSet<BibleEntryRevision> BibleEntryRevisions => Set<BibleEntryRevision>();
    public DbSet<BibleRevisionEvent> BibleRevisionEvents => Set<BibleRevisionEvent>();
    public DbSet<ChapterBibleBinding> ChapterBibleBindings => Set<ChapterBibleBinding>();
    public DbSet<PanelBibleVariant> PanelBibleVariants => Set<PanelBibleVariant>();
    public DbSet<BibleConceptComment> BibleConceptComments => Set<BibleConceptComment>();
    public DbSet<BibleGlossaryTerm> BibleGlossaryTerms => Set<BibleGlossaryTerm>();
    public DbSet<PipelineDefinition> PipelineDefinitions => Set<PipelineDefinition>();
    public DbSet<PipelineStage> PipelineStages => Set<PipelineStage>();
    public DbSet<StageTransition> StageTransitions => Set<StageTransition>();
    public DbSet<StageTask> StageTasks => Set<StageTask>();
    public DbSet<StageTaskLot> StageTaskLots => Set<StageTaskLot>();
    public DbSet<StageTaskSubmission> StageTaskSubmissions => Set<StageTaskSubmission>();
    public DbSet<AttentionItem> AttentionItems => Set<AttentionItem>();
    public DbSet<AttentionDigestEntry> AttentionDigestEntries => Set<AttentionDigestEntry>();

    // Each item and its notifications commit together. A competing scan can win either the
    // partial unique index on insert or the concurrency check on re-notification/closure.
    public async Task<bool> TrySaveAttentionAsync(AttentionItem item, IReadOnlyList<Notification> notifications,
        IReadOnlyList<AttentionDigestEntry> digestEntries, CancellationToken ct)
    {
        var inserting = Entry(item).State == EntityState.Added;
        Notifications.AddRange(notifications);
        AttentionDigestEntries.AddRange(digestEntries);
        try
        {
            await SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException ex) when (ex.Entries.Any(e => e.Entity == item)) { }
        catch (DbUpdateException ex) when (inserting && ex.InnerException is Npgsql.PostgresException
            { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation, ConstraintName: Configurations.Workflow.AttentionItemConfiguration.OpenIndex }) { }

        Entry(item).State = EntityState.Detached;
        foreach (var notification in notifications) Entry(notification).State = EntityState.Detached;
        foreach (var entry in digestEntries) Entry(entry).State = EntityState.Detached;
        foreach (var audit in AuditLogs.Local.Where(a => a.EntityId == item.Id.ToString() && Entry(a).State == EntityState.Added).ToList())
            Entry(audit).State = EntityState.Detached;
        return false;
    }

    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<ReaderNotificationPreference> ReaderNotificationPreferences => Set<ReaderNotificationPreference>();
    public DbSet<PushDevice> PushDevices => Set<PushDevice>();
    public DbSet<ChangeRequest> ChangeRequests => Set<ChangeRequest>();
    public DbSet<ConsistencyFinding> ConsistencyFindings => Set<ConsistencyFinding>();
    public DbSet<PanelForge.Domain.Entities.Preview.PreviewLink> PreviewLinks => Set<PanelForge.Domain.Entities.Preview.PreviewLink>();
    public DbSet<ExportJob> ExportJobs => Set<ExportJob>();
    public DbSet<PanelForge.Domain.Entities.Preview.PreviewLinkAccessLog> PreviewLinkAccessLogs => Set<PanelForge.Domain.Entities.Preview.PreviewLinkAccessLog>();
    public DbSet<PanelForge.Domain.Entities.Preview.PreviewFeedback> PreviewFeedback => Set<PanelForge.Domain.Entities.Preview.PreviewFeedback>();
    public DbSet<PanelForge.Domain.Entities.Preview.PageComment> PageComments => Set<PanelForge.Domain.Entities.Preview.PageComment>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<AssetReference> AssetReferences => Set<AssetReference>();
    public DbSet<AssetAccessLog> AssetAccessLogs => Set<AssetAccessLog>();
    public DbSet<Chapter> Chapters => Set<Chapter>();
    public DbSet<ChapterReview> ChapterReviews => Set<ChapterReview>();
    public DbSet<ScriptLine> ScriptLines => Set<ScriptLine>();
    public DbSet<ScriptComment> ScriptComments => Set<ScriptComment>();
    public DbSet<ScriptVersion> ScriptVersions => Set<ScriptVersion>();
    public DbSet<SubmittedScriptManifest> SubmittedScriptManifests => Set<SubmittedScriptManifest>();
    public DbSet<ChapterScriptWorkingCopy> ChapterScriptWorkingCopies => Set<ChapterScriptWorkingCopy>();
    public DbSet<Page> Pages => Set<Page>();
    public DbSet<Panel> Panels => Set<Panel>();
    public DbSet<FrameTemplate> FrameTemplates => Set<FrameTemplate>();
    public DbSet<ScriptLineBibleLink> ScriptLineBibleLinks => Set<ScriptLineBibleLink>();

    // Payments & Monetization
    public DbSet<ReaderWallet> ReaderWallets => Set<ReaderWallet>();
    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
    public DbSet<PaymentException> PaymentExceptions => Set<PaymentException>();
    public DbSet<SepayReconciliationDay> SepayReconciliationDays => Set<SepayReconciliationDay>();
    public DbSet<PlatformBankAccount> PlatformBankAccounts => Set<PlatformBankAccount>();
    public DbSet<StorageUsageSnapshot> StorageUsageSnapshots => Set<StorageUsageSnapshot>();
    public DbSet<PanelForge.Domain.Entities.Platform.PlatformEmailSettings> PlatformEmailSettings => Set<PanelForge.Domain.Entities.Platform.PlatformEmailSettings>();
    public DbSet<PanelForge.Domain.Entities.Platform.PlatformEmailTemplate> PlatformEmailTemplates => Set<PanelForge.Domain.Entities.Platform.PlatformEmailTemplate>();
    public DbSet<PanelForge.Domain.Entities.Platform.EmailDeliveryLog> EmailDeliveryLogs => Set<PanelForge.Domain.Entities.Platform.EmailDeliveryLog>();
    public DbSet<StudioPlan> StudioPlans => Set<StudioPlan>();
    public DbSet<StudioResourcePrice> StudioResourcePrices => Set<StudioResourcePrice>();
    public DbSet<ChapterEntitlement> ChapterEntitlements => Set<ChapterEntitlement>();
    public DbSet<PanelForge.Domain.Entities.Content.SeriesRating> SeriesRatings => Set<PanelForge.Domain.Entities.Content.SeriesRating>();
    public DbSet<PanelForge.Domain.Entities.Content.ChapterView> ChapterViews => Set<PanelForge.Domain.Entities.Content.ChapterView>();
    public DbSet<PanelForge.Domain.Entities.Content.ChapterReadSession> ChapterReadSessions => Set<PanelForge.Domain.Entities.Content.ChapterReadSession>();
    public DbSet<PanelForge.Domain.Entities.Content.ChapterReadershipMetric> ChapterReadershipMetrics => Set<PanelForge.Domain.Entities.Content.ChapterReadershipMetric>();
    public DbSet<PanelForge.Domain.Entities.Content.ChapterRating> ChapterRatings => Set<PanelForge.Domain.Entities.Content.ChapterRating>();
    public DbSet<PanelForge.Domain.Entities.Content.ReaderLibraryItem> ReaderLibraryItems => Set<PanelForge.Domain.Entities.Content.ReaderLibraryItem>();
    public DbSet<PanelForge.Domain.Entities.Content.PageKeepOutZones> PageKeepOutZones => Set<PanelForge.Domain.Entities.Content.PageKeepOutZones>();
    public DbSet<PanelForge.Domain.Entities.Content.ReaderReadingProgress> ReaderReadingProgress => Set<PanelForge.Domain.Entities.Content.ReaderReadingProgress>();
    public DbSet<PanelForge.Domain.Entities.Story.StoryArc> StoryArcs => Set<PanelForge.Domain.Entities.Story.StoryArc>();
    public DbSet<PanelForge.Domain.Entities.Story.ChapterSummary> ChapterSummaries => Set<PanelForge.Domain.Entities.Story.ChapterSummary>();
    public DbSet<PanelForge.Domain.Entities.Story.StoryFact> StoryFacts => Set<PanelForge.Domain.Entities.Story.StoryFact>();
    public DbSet<PanelForge.Domain.Entities.Story.StoryRevision> StoryRevisions => Set<PanelForge.Domain.Entities.Story.StoryRevision>();
    public DbSet<PanelForge.Domain.Entities.Story.StoryComment> StoryComments => Set<PanelForge.Domain.Entities.Story.StoryComment>();
    public DbSet<PanelForge.Domain.Entities.Collaboration.SeriesCollaboration> SeriesCollaborations => Set<PanelForge.Domain.Entities.Collaboration.SeriesCollaboration>();
    public DbSet<PanelForge.Domain.Entities.Story.StoryArcChapter> StoryArcChapters => Set<PanelForge.Domain.Entities.Story.StoryArcChapter>();
    public DbSet<PanelForge.Domain.Entities.Story.PlotThread> PlotThreads => Set<PanelForge.Domain.Entities.Story.PlotThread>();
    public DbSet<PanelForge.Domain.Entities.Story.PlotThreadBeat> PlotThreadBeats => Set<PanelForge.Domain.Entities.Story.PlotThreadBeat>();
    public DbSet<PanelForge.Domain.Entities.Story.PlotThreadEntryLink> PlotThreadEntryLinks => Set<PanelForge.Domain.Entities.Story.PlotThreadEntryLink>();

    public Task LockChapterAsync(Guid chapterId, CancellationToken cancellationToken = default) =>
        Database.IsRelational()
            ? Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM chapters WHERE id = {chapterId} FOR UPDATE", cancellationToken)
            : Task.CompletedTask;

    public async Task LockAiImageDraftAsync(AiImageDraft draft, CancellationToken cancellationToken = default)
    {
        if (Database.IsRelational())
            await Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM ai_image_drafts WHERE id = {draft.Id} FOR UPDATE", cancellationToken);
        await Entry(draft).ReloadAsync(cancellationToken);
    }

    public void DiscardChanges()
    {
        foreach (var entry in ChangeTracker.Entries().ToList())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.State = EntityState.Detached;
                    break;
                case EntityState.Modified:
                case EntityState.Deleted:
                    entry.CurrentValues.SetValues(entry.OriginalValues);
                    entry.State = EntityState.Unchanged;
                    break;
            }
        }
    }

    // NO KEY UPDATE: không chặn các INSERT có khoá ngoại tới studio_workspaces (ai_usage_records, ai_workflow_runs...).
    public Task LockWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default) =>
        Database.IsRelational()
            ? Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM studio_workspaces WHERE id = {workspaceId} FOR NO KEY UPDATE", cancellationToken)
            : Task.CompletedTask;

    // NO KEY UPDATE: không chặn các INSERT có khoá ngoại tới users (ví, bình luận, lượt đọc...).
    public Task LockUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
        Database.IsRelational()
            ? Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE id = {userId} FOR NO KEY UPDATE", cancellationToken)
            : Task.CompletedTask;

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // Chặn trước mọi bước khác: sau đó soft-delete đổi Deleted→Modified và audit mới được ghi.
        EnforceAppendOnly();

        var now = DateTime.UtcNow;
        var actorId = _currentUser?.UserId?.ToString();

        // Chụp trạng thái TRƯỚC khi đổi Deleted → Modified (soft-delete), để audit ghi đúng hành động DELETE.
        var tracked = ChangeTracker.Entries().ToList();
        Guid[] chapterIds = _chapterChanges is null ? [] : await ResolveChangedChaptersAsync(tracked, cancellationToken);
        var pending = new List<(EntityEntry Entry, string Action, string? ChangesJson)>();
        foreach (var entry in tracked)
        {
            if (entry.State is EntityState.Detached or EntityState.Unchanged)
                continue;

            // RefreshToken: đăng nhập / đăng xuất / thu hồi phiên được ghi bằng sự kiện LOGIN, LOGOUT, SESSIONS_REVOKED
            // ở tầng Application; không audit từng lần xoay vòng token.
            if (entry.Entity is not (AuditLog or AiUsageRecord or AssetAccessLog or Domain.Entities.Preview.PreviewLinkAccessLog
                    or Notification or AttentionDigestEntry or RefreshToken or ChapterScriptWorkingCopy)
                && !IsTechnicalOnlyUpdate(entry) && !IsAiUsageCounter(entry))
            {
                var action = entry.State switch
                {
                    EntityState.Added => "CREATE",
                    EntityState.Modified => "UPDATE",
                    EntityState.Deleted => "DELETE",
                    _ => entry.State.ToString().ToUpperInvariant()
                };
                pending.Add((entry, action, AuditChangeSerializer.Serialize(entry)));
            }

            // 1. Timestamps + người thực hiện (BR-18)
            if (entry.Entity is IAuditableEntity auditable)
            {
                switch (entry.State)
                {
                    case EntityState.Added:
                        // BibleRevisionEvent băm chính CreatedAt lúc Create (xem EventHash), không ghi đè thời điểm lưu.
                        if (entry.Entity is not BibleRevisionEvent) auditable.CreatedAt = now;
                        if (string.IsNullOrEmpty(auditable.CreatedBy)) auditable.CreatedBy = actorId;
                        break;
                    case EntityState.Modified:
                        auditable.UpdatedAt = now;
                        if (actorId is not null) auditable.UpdatedBy = actorId;
                        break;
                }
            }

            // 2. Chuyển xóa vật lý thành soft-delete — chỉ với entity thực sự map cột IsDeleted.
            //    Entity bỏ qua IsDeleted (Users, master data...) vẫn xóa vật lý như cấu hình của chúng.
            if (entry.Entity is ISoftDelete softDelete
                && entry.State == EntityState.Deleted
                && entry.Metadata.FindProperty(nameof(ISoftDelete.IsDeleted)) is not null)
            {
                entry.State = EntityState.Modified;
                softDelete.IsDeleted = true;
                softDelete.DeletedAt = now;
                softDelete.DeletedBy = actorId;

                if (entry.Entity is IAuditableEntity auditableEntity)
                {
                    auditableEntity.UpdatedAt = now;
                    if (actorId is not null) auditableEntity.UpdatedBy = actorId;
                }
            }
        }

        // 3. Audit trail (BR-18, UC-15): ai, làm gì, trên entity nào, thay đổi gì
        if (pending.Count > 0)
        {
            var workspaceBySeries = await ResolveSeriesWorkspacesAsync(pending.Select(p => p.Entry), cancellationToken);

            foreach (var (entry, action, changesJson) in pending)
            {
                var entityName = entry.Metadata.ClrType.Name;
                var entityId = entry.Properties.FirstOrDefault(p => p.Metadata.Name == "Id")?.CurrentValue?.ToString();

                AuditLogs.Add(AuditLog.Create(
                    action: $"{action}_{entityName.ToUpperInvariant()}",
                    entityName: entityName,
                    entityId: entityId,
                    workspaceId: ResolveWorkspaceId(entry, workspaceBySeries),
                    userId: _currentUser?.UserId,
                    userEmail: _currentUser?.Email,
                    changesJson: changesJson,
                    ipAddress: _currentUser?.IpAddress,
                    details: $"{action} {entityName} (ID: {entityId})"
                ));
            }
        }

        var recipients = ChangeTracker.Entries<Notification>()
            .Where(e => e.State == EntityState.Added
                || (e.State == EntityState.Modified && e.Entity.ReadAt == null && e.Property(n => n.Title).IsModified))
            .Select(e => e.Entity.UserId)
            .ToList();

        var saved = await base.SaveChangesAsync(cancellationToken);
        await RecordChapterChangesAsync(chapterIds);
        _unsignaledRecipients.UnionWith(recipients);
        // Trong transaction: đợi commit mới báo, để client tải lại thấy đúng dữ liệu (NotificationSignalInterceptor)
        if (Database.CurrentTransaction is null)
            await FlushNotificationSignalsAsync();

        return saved;
    }

    /// <summary>
    /// UC-14: báo realtime cho người nhận thông báo vừa lưu (đã commit). Lỗi SignalR chỉ bị bỏ qua:
    /// dữ liệu đã lưu, client vẫn polling định kỳ nên không mất thông báo.
    /// </summary>
    internal async Task FlushNotificationSignalsAsync(CancellationToken cancellationToken = default)
    {
        if (_unsignaledRecipients.Count == 0) return;
        var userIds = _unsignaledRecipients.ToList();
        _unsignaledRecipients.Clear();
        if (_notificationSignal is null) return;

        try
        {
            await _notificationSignal.NotifyAsync(userIds, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // ponytail: bỏ qua lỗi gửi tín hiệu; polling phía client là đường dự phòng
        }
    }

    /// <summary>Transaction rollback: thông báo không được lưu nên không báo.</summary>
    internal void DiscardNotificationSignals() => _unsignaledRecipients.Clear();

    /// <summary>
    /// Các entity lịch sử append-only (Module 4, BR-01) và các cột nghiệp vụ được phép đổi sau khi tạo.
    /// Cột audit (UpdatedAt/UpdatedBy) do SaveChanges tự gán nên không liệt kê ở đây (xem TechnicalColumns).
    /// </summary>
    private static readonly Dictionary<Type, HashSet<string>> AppendOnlyEntities = new()
    {
        // MarkSubmitted: gửi duyệt ghi thời điểm và người gửi. Gửi lại nội dung trùng dùng lại bản cũ (CommitAsync) nên cho phép đổi.
        [typeof(ScriptVersion)] = [nameof(ScriptVersion.SubmittedAt), nameof(ScriptVersion.SubmittedById)],
        // ReassignPanel: bố cục trang đổi làm khung cũ bị thay (PageLayoutReplacer). Tạm giữ, xem ghi chú ở AssetReference.ReassignPanel.
        [typeof(AssetReference)] = [nameof(AssetReference.PanelId)],
        [typeof(ChapterSnapshot)] = [],
        // D2: manifest lúc gửi duyệt kịch bản, chỉ insert
        [typeof(SubmittedScriptManifest)] = [],
        [typeof(AuditLog)] = [],
        [typeof(BibleRevisionEvent)] = [],
        [typeof(Domain.Entities.Story.StoryRevision)] = [],
        [typeof(ConsistencyFindingEvent)] = [],
    };

    // SaveChanges đồng bộ không đi qua SaveChangesAsync: vẫn phải chạy guard, nếu không lịch sử bị sửa được.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceAppendOnly();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    /// <summary>
    /// Chặn xoá (kể cả soft-delete) và sửa cột nghiệp vụ trên lịch sử append-only.
    /// Ngoại lệ: sự kiện nháp (Created/DraftOverwritten) bị xoá theo nháp Bible chưa có lịch sử duyệt.
    /// </summary>
    private void EnforceAppendOnly()
    {
        foreach (var entry in ChangeTracker.Entries().ToList())
        {
            if (entry.State is not (EntityState.Deleted or EntityState.Modified)) continue;
            if (!AppendOnlyEntities.TryGetValue(entry.Metadata.ClrType, out var allowed)) continue;

            var entityName = entry.Metadata.ClrType.Name;
            var id = entry.Property("Id").CurrentValue;
            if (entry.State == EntityState.Deleted)
            {
                if (entry.Entity is BibleRevisionEvent ev && IsDraftEventOfDeletedRevision(ev)) continue;
                throw new InvalidOperationException($"Không được xoá {entityName} (ID: {id}): lịch sử append-only (BR-01).");
            }

            foreach (var property in entry.Properties.Where(p => p.IsModified))
            {
                var name = property.Metadata.Name;
                if (allowed.Contains(name) || TechnicalColumns.Contains(name)) continue;
                throw new InvalidOperationException($"Không được sửa {entityName}.{name} (ID: {id}): lịch sử append-only (BR-01).");
            }
        }
    }

    /// <summary>Sự kiện nháp của revision đang bị xoá (cascade). Revision đã có lịch sử duyệt được handler chặn trước.</summary>
    private bool IsDraftEventOfDeletedRevision(BibleRevisionEvent ev) =>
        ev.Type is BibleRevisionEventType.Created or BibleRevisionEventType.DraftOverwritten
        && ChangeTracker.Entries<BibleEntryRevision>()
            .Any(r => r.Entity.Id == ev.BibleEntryRevisionId && r.State == EntityState.Deleted);

    // Cột kỹ thuật: đổi riêng chúng (chạm UpdatedAt, tăng Version concurrency) không phải thao tác nghiệp vụ.
    private static readonly HashSet<string> TechnicalColumns = ["UpdatedAt", "UpdatedBy", "Version"];

    private static bool OnlyModified(EntityEntry entry, Func<string, bool> allowed)
        => entry.State == EntityState.Modified
           && entry.Properties.Where(p => p.IsModified).All(p => allowed(p.Metadata.Name));

    private static bool IsTechnicalOnlyUpdate(EntityEntry entry) => OnlyModified(entry, TechnicalColumns.Contains);

    // Bộ đếm token AI tăng sau mỗi lần gọi (đã có AiUsageRecord); đổi cấu hình AI thật vẫn được audit.
    private static bool IsAiUsageCounter(EntityEntry entry)
        => entry.Entity is WorkspaceAiConfig
           && OnlyModified(entry, n => n == nameof(WorkspaceAiConfig.UsedTokensCurrentMonth) || TechnicalColumns.Contains(n));

    /// <summary>WorkspaceId của bản ghi audit: cột WorkspaceId, chính Workspace, hoặc suy ra qua SeriesId.</summary>
    private static Guid? ResolveWorkspaceId(EntityEntry entry, IReadOnlyDictionary<Guid, Guid> workspaceBySeries)
    {
        if (entry.Entity is StudioWorkspace workspace) return workspace.Id;
        if (entry.Metadata.FindProperty("WorkspaceId") is not null
            && entry.Property("WorkspaceId").CurrentValue is Guid wsId) return wsId;
        if (entry.Metadata.FindProperty("SeriesId") is not null
            && entry.Property("SeriesId").CurrentValue is Guid seriesId
            && workspaceBySeries.TryGetValue(seriesId, out var seriesWsId)) return seriesWsId;
        return null;
    }

    private async Task<IReadOnlyDictionary<Guid, Guid>> ResolveSeriesWorkspacesAsync(
        IEnumerable<EntityEntry> entries, CancellationToken cancellationToken)
    {
        var seriesIds = entries
            .Where(e => e.Metadata.FindProperty("WorkspaceId") is null && e.Metadata.FindProperty("SeriesId") is not null)
            .Select(e => e.Property("SeriesId").CurrentValue)
            .OfType<Guid>()
            .Distinct()
            .ToList();

        if (seriesIds.Count == 0) return new Dictionary<Guid, Guid>();

        // Series mới thêm trong cùng lần lưu chưa có trong DB → lấy từ ChangeTracker
        var result = ChangeTracker.Entries<Series>()
            .Where(e => seriesIds.Contains(e.Entity.Id))
            .ToDictionary(e => e.Entity.Id, e => e.Entity.WorkspaceId);

        var missing = seriesIds.Where(id => !result.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            var fromDb = await Series.IgnoreQueryFilters().AsNoTracking()
                .Where(s => missing.Contains(s.Id))
                .Select(s => new { s.Id, s.WorkspaceId })
                .ToListAsync(cancellationToken);
            foreach (var s in fromDb) result[s.Id] = s.WorkspaceId;
        }

        return result;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PanelForgeDbContext).Assembly);

        // Cột chưa được đặt tên trong Configuration (chủ yếu từ BaseEntity: CreatedBy, IsDeleted...)
        // mặc định lấy tên PascalCase → đổi sang snake_case cho đồng nhất với các cột còn lại.
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                var columnName = property.GetColumnName();
                if (columnName.Any(char.IsUpper))
                    property.SetColumnName(ToSnakeCase(columnName));
            }
        }

        // 3. Tự động áp dụng Global Query Filter cho tất cả các Entity kế thừa ISoftDelete (chỉ khi IsDeleted thực sự được map vào bảng DB)
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (typeof(ISoftDelete).IsAssignableFrom(entityType.ClrType))
            {
                var isDeletedProperty = entityType.FindProperty(nameof(ISoftDelete.IsDeleted));
                if (isDeletedProperty != null)
                {
                    var method = typeof(PanelForgeDbContext)
                        .GetMethod(nameof(ConfigureSoftDeleteFilter), BindingFlags.NonPublic | BindingFlags.Static)?
                        .MakeGenericMethod(entityType.ClrType);

                    method?.Invoke(null, [modelBuilder]);
                }
            }
        }
    }

    private static string ToSnakeCase(string name) =>
        Regex.Replace(name, "(?<=[a-z0-9])([A-Z])", "_$1").ToLowerInvariant();

    private static void ConfigureSoftDeleteFilter<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ISoftDelete
    {
        modelBuilder.Entity<TEntity>().HasQueryFilter(e => !e.IsDeleted);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>()
                            .HaveColumnType("timestamptz");
    }
}
