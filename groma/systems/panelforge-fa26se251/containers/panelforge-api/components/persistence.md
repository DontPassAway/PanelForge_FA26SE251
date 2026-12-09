---
type: C4 Component
title: Lưu trữ dữ liệu
status: stable
groma:
  id: persistence
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20260928145244_InitialCreate.cs
      symbol: InitialCreate
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20260930050014_AddRefreshTokensAndOtpLockout.cs
      symbol: AddRefreshTokensAndOtpLockout
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261002044056_AddAiMultiAgent.cs
      symbol: AddAiMultiAgent
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261002105126_AddAiWorkflowTypes.cs
      symbol: AddAiWorkflowTypes
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261006085955_AddStoryArcAndChapterOutline.cs
      symbol: AddStoryArcAndChapterOutline
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261006092223_AddBibleRevisionLock.cs
      symbol: AddBibleRevisionLock
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261006094032_AddSessionPolicy.cs
      symbol: AddSessionPolicy
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261006095242_AddImageQuota.cs
      symbol: AddImageQuota
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261006113220_AddAssignmentDependency.cs
      symbol: AddAssignmentDependency
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261006114300_AddStageProgress.cs
      symbol: AddStageProgress
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261006123137_AddNotifications.cs
      symbol: AddNotifications
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261006124906_AddSubmissionsAndChangeRequests.cs
      symbol: AddSubmissionsAndChangeRequests
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261006130107_AddArtworkAssets.cs
      symbol: AddArtworkAssets
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261006145705_PanelSceneAndScriptLinePanel.cs
      symbol: PanelSceneAndScriptLinePanel
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261007025420_AddChapterReviews.cs
      symbol: AddChapterReviews
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261008015024_AddFrameTemplates.cs
      symbol: AddFrameTemplates
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261008015818_AddScriptLineBibleLinks.cs
      symbol: AddScriptLineBibleLinks
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261008084017_AddPanelArtwork.cs
      symbol: AddPanelArtwork
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261008090649_SoftDeleteAwareNumberIndexes.cs
      symbol: SoftDeleteAwareNumberIndexes
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261008092201_AddConsistencyFindings.cs
      symbol: AddConsistencyFindings
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261008093110_ChangeRequestArtworkVersion.cs
      symbol: ChangeRequestArtworkVersion
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261008094811_SubmissionRevisionRef.cs
      symbol: SubmissionRevisionRef
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261008100648_ChangeRequestPanel.cs
      symbol: ChangeRequestPanel
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261008110325_AddPreviewLinks.cs
      symbol: AddPreviewLinks
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261011131227_TempTest.cs
      symbol: TempTest
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261011142800_AddSessionDeviceMetadata.cs
      symbol: AddSessionDeviceMetadata
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261011162000_AddMultipleAssignmentDependencies.cs
      symbol: AddMultipleAssignmentDependencies
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261013055614_LinkPreviewFeedbackChangeRequest.cs
      symbol: LinkPreviewFeedbackChangeRequest
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261013063057_AddExportJobs.cs
      symbol: AddExportJobs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261013072036_AddSubmissionPanelLayout.cs
      symbol: AddSubmissionPanelLayout
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261014061320_AddNarrationMode.cs
      symbol: AddNarrationMode
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261016063832_AddPipelineStageIsEnabled.cs
      symbol: AddPipelineStageIsEnabled
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261016072153_AddBibleRevisionStageRange.cs
      symbol: AddBibleRevisionStageRange
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261017020256_AddChapterSnapshots.cs
      symbol: AddChapterSnapshots
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261017021717_AddPanelSceneVersion.cs
      symbol: AddPanelSceneVersion
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261017074516_AddSubmissionCanvasVersions.cs
      symbol: AddSubmissionCanvasVersions
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261019040501_AddSeriesCoverImage.cs
      symbol: AddSeriesCoverImage
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261020121135_AddUserProfileCoverPreset.cs
      symbol: AddUserProfileCoverPreset
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261020124938_AddSeriesAvatarBanner.cs
      symbol: AddSeriesAvatarBanner
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261020233000_AddWorkspaceCoverImage.cs
      symbol: AddWorkspaceCoverImage
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261021135500_AddWorkspaceMemberStatus.cs
      symbol: AddWorkspaceMemberStatus
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261022004500_AddSeriesMembersAndFilteredIndex.cs
      symbol: AddSeriesMembersAndFilteredIndex
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261022015214_AssignmentTransferImpactReview.cs
      symbol: AssignmentTransferImpactReview
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261023075951_AddFreezeScriptAndBibleReviewLifecycle.cs
      symbol: AddFreezeScriptAndBibleReviewLifecycle
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261031090000_BackfillSeriesMembersFromAssignments.cs
      symbol: BackfillSeriesMembersFromAssignments
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261031100000_SyncSeriesMemberRolesWithWorkspace.cs
      symbol: SyncSeriesMemberRolesWithWorkspace
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261102082134_AddAssignmentBatchAndGranularity.cs
      symbol: AddAssignmentBatchAndGranularity
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261102122100_AddChapterCover.cs
      symbol: AddChapterCover
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261102130404_AddBibleRevisionEvents.cs
      symbol: AddBibleRevisionEvents
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261102162204_AddScriptFlowV25Enhancements.cs
      symbol: AddScriptFlowV25Enhancements
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261103071554_AddChapterScripts.cs
      symbol: AddChapterScripts
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261103094805_AddChapterScriptContentHash.cs
      symbol: AddChapterScriptContentHash
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261103132612_AddAuditLogWorkspaceTimestampIndex.cs
      symbol: AddAuditLogWorkspaceTimestampIndex
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261104072816_OptimizeDatabaseIndexesAndCleanLegacy.cs
      symbol: OptimizeDatabaseIndexesAndCleanLegacy
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261104125821_RemoveWorkspaceMemberStatusDefault.cs
      symbol: RemoveWorkspaceMemberStatusDefault
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261111041619_AddPaymentAndMonetization.cs
      symbol: AddPaymentAndMonetization
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261111055121_AddScriptAnchorsToChangeRequests.cs
      symbol: AddScriptAnchorsToChangeRequests
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261112040000_AddReviewerNameToPreviewFeedback.cs
      symbol: AddReviewerNameToPreviewFeedback
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261112090000_AddSeriesIsCompleted.cs
      symbol: AddSeriesIsCompleted
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261112120000_AddChapterViews.cs
      symbol: AddChapterViews
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261113031000_AddScriptLineKindAndPanelDirection.cs
      symbol: AddScriptLineKindAndPanelDirection
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261113034345_AddPaidPageLocks.cs
      symbol: AddPaidPageLocks
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261113042404_AddLanguageEditionsRatingsAndDefaultPageLocks.cs
      symbol: AddLanguageEditionsRatingsAndDefaultPageLocks
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261113060326_SwitchToChapterPreviewPages.cs
      symbol: SwitchToChapterPreviewPages
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261113062115_AddScriptStatusLifecycle.cs
      symbol: AddScriptStatusLifecycle
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261113063126_AddScriptComments.cs
      symbol: AddScriptComments
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261113065044_AddScriptVersions.cs
      symbol: AddScriptVersions
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261114033808_AddStageTaskGrid.cs
      symbol: AddStageTaskGrid
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261114043314_AddStageTaskSubmissions.cs
      symbol: AddStageTaskSubmissions
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261114051740_AddSeriesBibleBindingsAndVariants.cs
      symbol: AddSeriesBibleBindingsAndVariants
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261114054042_AddBibleConceptVersionsAndComments.cs
      symbol: AddBibleConceptVersionsAndComments
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261114054909_AddPreviewFeedbackStageTask.cs
      symbol: AddPreviewFeedbackStageTask
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261114063622_AddChapterFrozenScriptVersionId.cs
      symbol: AddChapterFrozenScriptVersionId
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261114091008_AddStageTaskSubmissionSnapshot.cs
      symbol: AddStageTaskSubmissionSnapshot
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261114115859_RemoveLegacyBibleMechanisms.cs
      symbol: RemoveLegacyBibleMechanisms
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261114140325_AddBr34LanguageEditions.cs
      symbol: AddBr34LanguageEditions
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261114161005_RemoveBibleEntryAliases.cs
      symbol: RemoveBibleEntryAliases
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261115043110_RelinkPageLayoutReferences.cs
      symbol: RelinkPageLayoutReferences
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261115051144_AddChangeRequestGroupsAndLayer.cs
      symbol: AddChangeRequestGroupsAndLayer
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261115072204_AddChapterHandOffStateAndFields.cs
      symbol: AddChapterHandOffStateAndFields
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261115133531_ZzMergeCheck.cs
      symbol: ZzMergeCheck
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261116042924_AddStageTaskReopenReason.cs
      symbol: AddStageTaskReopenReason
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261116082637_ConvertWriterEndorsedBibleRevisions.cs
      symbol: ConvertWriterEndorsedBibleRevisions
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261116082910_ConvertEndorsedBibleRevisionEvents.cs
      symbol: ConvertEndorsedBibleRevisionEvents
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261116084822_ConvertPublishedChapterStatus.cs
      symbol: ConvertPublishedChapterStatus
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261116094533_AlignLegacyPipelinesWithGrid.cs
      symbol: AlignLegacyPipelinesWithGrid
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261117134537_BibleRevisionVersionIndexIgnoresDeleted.cs
      symbol: BibleRevisionVersionIndexIgnoresDeleted
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261117140501_ConcurrencyTokensForWorkspaceAndBible.cs
      symbol: ConcurrencyTokensForWorkspaceAndBible
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261118092226_SyncDefaultAiModels.cs
      symbol: SyncDefaultAiModels
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261119020352_AddSeriesReleaseMetadata.cs
      symbol: AddSeriesReleaseMetadata
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261119041203_MoveMonetizationToChapterEdition.cs
      symbol: MoveMonetizationToChapterEdition
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261119055209_DropJapaneseReleaseLanguage.cs
      symbol: DropJapaneseReleaseLanguage
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261120063457_AddReaderLibrary.cs
      symbol: AddReaderLibrary
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261121140358_AddPageKeepOutZones.cs
      symbol: AddPageKeepOutZones
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261124015401_SyncGemini3DefaultModels.cs
      symbol: SyncGemini3DefaultModels
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261125014722_AddAiProviderCredentials.cs
      symbol: AddAiProviderCredentials
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261125020744_PaymentConcurrencyTokens.cs
      symbol: PaymentConcurrencyTokens
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261125025309_AddWorkspaceAiImageProvider.cs
      symbol: AddWorkspaceAiImageProvider
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261125065631_MoveStudioAiKeysToSharedCredentials.cs
      symbol: MoveStudioAiKeysToSharedCredentials
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261125074624_AddDefaultAiProviderFlags.cs
      symbol: AddDefaultAiProviderFlags
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261126035101_AddBibleWorkflowSafeguards.cs
      symbol: AddBibleWorkflowSafeguards
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261126044204_AddRefreezeScriptAndWorkingCopies.cs
      symbol: AddRefreezeScriptAndWorkingCopies
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261126095525_SimplifyBibleEntrySchema.cs
      symbol: SimplifyBibleEntrySchema
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261126134429_AssignAutomationFoundation.cs
      symbol: AssignAutomationFoundation
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261126175800_VariantScopedBibleVersioning.cs
      symbol: VariantScopedBibleVersioning
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261127094155_AddPageComments.cs
      symbol: AddPageComments
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261127132303_EnforceSingleActivePublisher.cs
      symbol: EnforceSingleActivePublisher
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261127133223_AddTwoFactorLastUsedStep.cs
      symbol: AddTwoFactorLastUsedStep
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261127135641_AddTwoFactorRecoveryCodes.cs
      symbol: AddTwoFactorRecoveryCodes
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128050000_MoveMangaColorGateToInk.cs
      symbol: MoveMangaColorGateToInk
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128051000_AddPanelBalloonCheck.cs
      symbol: AddPanelBalloonCheck
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128060626_AddStageTaskChangeRequests.cs
      symbol: AddStageTaskChangeRequests
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128063022_BackfillBibleConceptEventPointers.cs
      symbol: BackfillBibleConceptEventPointers
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128135558_RemoveScriptReopenAndImpactFlags.cs
      symbol: RemoveScriptReopenAndImpactFlags
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128151901_AddStageTaskFlaggedPanelIds.cs
      symbol: AddStageTaskFlaggedPanelIds
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128183930_AddScriptCommentResolution.cs
      symbol: AddScriptCommentResolution
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128190109_AddChangeRequestObjectionAndReworkRound.cs
      symbol: AddChangeRequestObjectionAndReworkRound
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261129052959_AddLanguageEditionBranch.cs
      symbol: AddLanguageEditionBranch
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261129161803_ConsistencyFindingHistoryAndPanel.cs
      symbol: ConsistencyFindingHistoryAndPanel
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261130025520_NotificationSeriesAndBibleEntry.cs
      symbol: NotificationSeriesAndBibleEntry
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Ai/AiAgentStepConfiguration.cs
      symbol: AiAgentStepConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Ai/AiProviderCredentialConfiguration.cs
      symbol: AiProviderCredentialConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Ai/AiSuggestionConfiguration.cs
      symbol: AiSuggestionConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Ai/AiSuggestionDecisionConfiguration.cs
      symbol: AiSuggestionDecisionConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Ai/AiUsageRecordConfiguration.cs
      symbol: AiUsageRecordConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Ai/AiWorkflowRunConfiguration.cs
      symbol: AiWorkflowRunConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Assets/AssetConfigurations.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workflow/AssignmentConfiguration.cs
      symbol: AssignmentConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/AuditChangeSerializer.cs
      symbol: AuditChangeSerializer
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Audit/AuditLogConfiguration.cs
      symbol: AuditLogConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Bible/BibleConceptCommentConfiguration.cs
      symbol: BibleConceptCommentConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Bible/BibleEntryConfiguration.cs
      symbol: BibleEntryConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Bible/BibleEntryRevisionConfiguration.cs
      symbol: BibleEntryRevisionConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Bible/BibleGlossaryTermConfiguration.cs
      symbol: BibleGlossaryTermConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Bible/BibleRevisionEventConfiguration.cs
      symbol: BibleRevisionEventConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workflow/ChangeRequestConfiguration.cs
      symbol: ChangeRequestConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ChapterBibleBindingConfiguration.cs
      symbol: ChapterBibleBindingConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ChapterConfiguration.cs
      symbol: ChapterConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ChapterEditionConfiguration.cs
      symbol: ChapterEditionConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Payments/ChapterEntitlementConfiguration.cs
      symbol: ChapterEntitlementConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ChapterReviewConfiguration.cs
      symbol: ChapterReviewConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ChapterScriptConfiguration.cs
      symbol: ChapterScriptConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ChapterScriptWorkingCopyConfiguration.cs
      symbol: ChapterScriptWorkingCopyConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ChapterSnapshotConfiguration.cs
      symbol: ChapterSnapshotConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ChapterViewConfiguration.cs
      symbol: ChapterViewConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ConsistencyFindingConfiguration.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ConsistencyRuleConfiguration.cs
      symbol: ConsistencyRuleConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ContentRevisionConfiguration.cs
      symbol: ContentRevisionConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/DatabaseConnection.cs
      symbol: DatabaseConnection
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Seeders/DemoComicSeeder.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Seeders/DemoPipelineSeeder.cs
      symbol: DemoPipelineSeeder
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Seeders/DevUserSeeder.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/MasterData/ElementTypeMasterDataConfiguration.cs
      symbol: ElementTypeMasterDataConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Publishing/ExportJobConfiguration.cs
      symbol: ExportJobConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/MasterData/ExportPresetConfiguration.cs
      symbol: ExportPresetConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/FrameTemplateConfiguration.cs
      symbol: FrameTemplateConfiguration
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Persistence/IPageRepository.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Persistence/IPanelForgeDbContext.cs
      symbol: IPanelForgeDbContext
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Persistence/IUnitOfWork.cs
      symbol: IUnitOfWork
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/EventStore/MartenPageRepository.cs
      symbol: MartenPageRepository
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Seeders/MasterDataSeeder.cs
      symbol: MasterDataSeeder
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workflow/NotificationConfiguration.cs
      symbol: NotificationConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Preview/PageCommentConfiguration.cs
      symbol: PageCommentConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/PageConfiguration.cs
      symbol: PageConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/PageKeepOutZonesConfiguration.cs
      symbol: PageKeepOutZonesConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/EventStore/Projections/PageProjection.cs
      symbol: PageProjection
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/PanelBibleVariantConfiguration.cs
      symbol: PanelBibleVariantConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/PanelConfiguration.cs
      symbol: PanelConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/PanelForgeDbContext.cs
      symbol: PanelForgeDbContext
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/PanelForgeDbContextFactory.cs
      symbol: PanelForgeDbContextFactory
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/PanelForgeDbContextModelSnapshot.cs
      symbol: PanelForgeDbContextModelSnapshot
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Seeders/PaymentDemoSeeder.cs
      symbol: PaymentDemoSeeder
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Payments/PaymentTransactionConfiguration.cs
      symbol: PaymentTransactionConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workflow/PipelineDefinitionConfiguration.cs
      symbol: PipelineDefinitionConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workflow/PipelineStageConfiguration.cs
      symbol: PipelineStageConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/MasterData/PipelineTemplateConfiguration.cs
      symbol: PipelineTemplateConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/MasterData/PipelineTemplateStageConfiguration.cs
      symbol: PipelineTemplateStageConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Preview/PreviewConfigurations.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ReaderLibraryConfiguration.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Payments/ReaderWalletConfiguration.cs
      symbol: ReaderWalletConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Identity/RefreshTokenConfiguration.cs
      symbol: RefreshTokenConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/SceneConfiguration.cs
      symbol: SceneConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ScriptCommentConfiguration.cs
      symbol: ScriptCommentConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ScriptLineBibleLinkConfiguration.cs
      symbol: ScriptLineBibleLinkConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ScriptLineConfiguration.cs
      symbol: ScriptLineConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ScriptVersionConfiguration.cs
      symbol: ScriptVersionConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Bible/SeriesBibleConfiguration.cs
      symbol: SeriesBibleConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/SeriesConfiguration.cs
      symbol: SeriesConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/SeriesMemberConfiguration.cs
      symbol: SeriesMemberConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/SeriesRatingConfiguration.cs
      symbol: SeriesRatingConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workflow/StageProgressConfiguration.cs
      symbol: StageProgressConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workflow/StageTaskConfiguration.cs
      symbol: StageTaskConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workflow/StageTaskLotConfiguration.cs
      symbol: StageTaskLotConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workflow/StageTaskSubmissionConfiguration.cs
      symbol: StageTaskSubmissionConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workflow/StageTransitionConfiguration.cs
      symbol: StageTransitionConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workspaces/StudioWorkspaceConfiguration.cs
      symbol: StudioWorkspaceConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workflow/SubmissionConfiguration.cs
      symbol: SubmissionConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/TypographyPresetConfiguration.cs
      symbol: TypographyPresetConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/UnitOfWork.cs
      symbol: UnitOfWork
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Identity/UserConfiguration.cs
      symbol: UserConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Identity/UserRememberedDeviceConfiguration.cs
      symbol: UserRememberedDeviceConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workspaces/WorkspaceAiConfigConfiguration.cs
      symbol: WorkspaceAiConfigConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workspaces/WorkspaceAutomationSettingsConfiguration.cs
      symbol: WorkspaceAutomationSettingsConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workspaces/WorkspaceMemberConfiguration.cs
      symbol: WorkspaceMemberConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261130034912_AddBibleGlossaryTerms.cs
      symbol: AddBibleGlossaryTerms
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128035047_AddWorkspaceAiConfigConcurrencyToken.cs
      symbol: AddWorkspaceAiConfigConcurrencyToken
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128035356_ReclassifyAdminRefundTransactions.cs
      symbol: ReclassifyAdminRefundTransactions
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128040129_AddPaymentProviderReference.cs
      symbol: AddPaymentProviderReference
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128041122_AddPlatformBankAccounts.cs
      symbol: AddPlatformBankAccounts
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128041210_AddQuotaPoliciesAndIncreaseRequests.cs
      symbol: AddQuotaPoliciesAndIncreaseRequests
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128042048_DropStudioBankColumns.cs
      symbol: DropStudioBankColumns
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128054339_AddQuotaPolicyAiDefaultAndWarning.cs
      symbol: AddQuotaPolicyAiDefaultAndWarning
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128055922_AddAiWorkflowRunReservedTokens.cs
      symbol: AddAiWorkflowRunReservedTokens
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128062957_AddAiRequestLimits.cs
      symbol: AddAiRequestLimits
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128064236_AddUploadLimitPolicies.cs
      symbol: AddUploadLimitPolicies
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128065641_AddStudioPackagePrices.cs
      symbol: AddStudioPackagePrices
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128083317_AddStudioResourcePools.cs
      symbol: AddStudioResourcePools
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128091610_AddPlatformEmailSettings.cs
      symbol: AddPlatformEmailSettings
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128095114_AddEmailDeliveryLogs.cs
      symbol: AddEmailDeliveryLogs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128100036_AddPlatformEmailTemplates.cs
      symbol: AddPlatformEmailTemplates
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128125401_SplitEmailTemplateIntoPlainTextParts.cs
      symbol: SplitEmailTemplateIntoPlainTextParts
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128162655_AddSubmittedScriptManifests.cs
      symbol: AddSubmittedScriptManifests
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128163222_AddStudioPlans.cs
      symbol: AddStudioPlans
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261128171428_MakeWorkingCopyBaseVersionNullable.cs
      symbol: MakeWorkingCopyBaseVersionNullable
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261130112302_AddReadershipMetricsAndChapterRatings.cs
      symbol: AddReadershipMetricsAndChapterRatings
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261130112830_AddEditionLocalizedMetadata.cs
      symbol: AddEditionLocalizedMetadata
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261130120441_AddChangeRequestDisputeRoundAndKeep.cs
      symbol: AddChangeRequestDisputeRoundAndKeep
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261130124728_AddPageTranslationReview.cs
      symbol: AddPageTranslationReview
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261130145142_AddEditionLocalizedCover.cs
      symbol: AddEditionLocalizedCover
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261130153516_AddChapterArchive.cs
      symbol: AddChapterArchive
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261201035829_AddPageTranslationAssignee.cs
      symbol: AddPageTranslationAssignee
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261202032909_AddTranslationGovernance.cs
      symbol: AddTranslationGovernance
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261202044904_AddTranslationProviderFlags.cs
      symbol: AddTranslationProviderFlags
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203090600_AddSeriesAiImageLevelAndArtworkAiSource.cs
      symbol: AddSeriesAiImageLevelAndArtworkAiSource
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203091558_AddPipelineStageAiImageTool.cs
      symbol: AddPipelineStageAiImageTool
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203093248_AddAiImageDrafts.cs
      symbol: AddAiImageDrafts
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203094839_AddAiImageDailyQuotaAndPreviousPanel.cs
      symbol: AddAiImageDailyQuotaAndPreviousPanel
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203115845_AddAccountSecurity.cs
      symbol: AddAccountSecurity
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203120000_EnforcePencilApprovalGate.cs
      symbol: EnforcePencilApprovalGate
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203130000_AddChapterSplitPlan.cs
      symbol: AddChapterSplitPlan
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203131323_UniquePageArtworkVersion.cs
      symbol: UniquePageArtworkVersion
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203140000_AddChapterEditionDueDate.cs
      symbol: AddChapterEditionDueDate
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203160000_AddScriptLineSfxHint.cs
      symbol: AddScriptLineSfxHint
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203173000_AddEditionHandover.cs
      symbol: AddEditionHandover
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203190000_AddStudioPublisherGrants.cs
      symbol: AddStudioPublisherGrants
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261203200000_AddEditionBalloonChangeRequests.cs
      symbol: AddEditionBalloonChangeRequests
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261204021722_AddAiImageDraftDownloads.cs
      symbol: AddAiImageDraftDownloads
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261204030152_AddAiReviewMode.cs
      symbol: AddAiReviewMode
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261204034613_AddAssetReferenceAiMarkClearance.cs
      symbol: AddAssetReferenceAiMarkClearance
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261204035907_AddAssetReferenceAiBackgroundKept.cs
      symbol: AddAssetReferenceAiBackgroundKept
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261204041252_AddAiImageDraftContentFingerprint.cs
      symbol: AddAiImageDraftContentFingerprint
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261204042024_AddWorkspaceAiImageBlockedTerms.cs
      symbol: AddWorkspaceAiImageBlockedTerms
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261204042948_AddAiProviderCredentialDataPolicy.cs
      symbol: AddAiProviderCredentialDataPolicy
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261204044429_AddAiImageModelPinFallbackSeed.cs
      symbol: AddAiImageModelPinFallbackSeed
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261204050336_AddChangeRequestReason.cs
      symbol: AddChangeRequestReason
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261205040823_ChapterEditionXminConcurrency.cs
      symbol: ChapterEditionXminConcurrency
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261205084851_PublisherStudioMemberRole.cs
      symbol: PublisherStudioMemberRole
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Migrations/20261205091733_AddBibleArtistAssignment.cs
      symbol: AddBibleArtistAssignment
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Ai/AiImageDraftConfiguration.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ChapterRatingConfiguration.cs
      symbol: ChapterRatingConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ChapterReadershipMetricConfiguration.cs
      symbol: ChapterReadershipMetricConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/ChapterReadSessionConfiguration.cs
      symbol: ChapterReadSessionConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/EditionBalloonChangeRequestConfiguration.cs
      symbol: EditionBalloonChangeRequestConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Platform/EmailDeliveryLogConfiguration.cs
      symbol: EmailDeliveryLogConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/PageTranslationReviewConfiguration.cs
      symbol: PageTranslationReviewConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Payments/PlatformBankAccountConfiguration.cs
      symbol: PlatformBankAccountConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Platform/PlatformEmailSettingsConfiguration.cs
      symbol: PlatformEmailSettingsConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Platform/PlatformEmailTemplateConfiguration.cs
      symbol: PlatformEmailTemplateConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workspaces/QuotaIncreaseRequestConfiguration.cs
      symbol: QuotaIncreaseRequestConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workspaces/QuotaPolicyConfiguration.cs
      symbol: QuotaPolicyConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/SeriesLocalizationConfiguration.cs
      symbol: SeriesLocalizationConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Payments/StudioPackagePriceConfiguration.cs
      symbol: StudioPackagePriceConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Payments/StudioPlanConfiguration.cs
      symbol: StudioPlanConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workspaces/StudioResourcePoolConfiguration.cs
      symbol: StudioResourcePoolConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Payments/StudioResourcePriceConfiguration.cs
      symbol: StudioResourcePriceConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Content/SubmittedScriptManifestConfiguration.cs
      symbol: SubmittedScriptManifestConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Platform/TranslationProviderFlagConfiguration.cs
      symbol: TranslationProviderFlagConfiguration
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workspaces/TranslationUsageEntryConfiguration.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/Configurations/Workspaces/UploadLimitPolicyConfiguration.cs
      symbol: UploadLimitPolicyConfiguration
  technology: EF Core (Npgsql), Marten
description: DbContext, cấu hình bảng, migration, event store và seed dữ liệu.
---

Mọi tính năng đọc/ghi qua `IPanelForgeDbContext` / `IUnitOfWork`. EF Core quản lý bảng quan hệ (cấu hình theo từng entity, migration), Marten lưu event của Page trên cùng PostgreSQL. Có interceptor phát tín hiệu thông báo sau khi lưu, và seeder dữ liệu master/demo cho môi trường dev.

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.Infrastructure/Persistence/PanelForgeDbContext.cs](../../../../../../src/PanelForge.Infrastructure/Persistence/PanelForgeDbContext.cs) | [PostgreSQL](../../../../../externals/postgresql.md "postgresql") | Lưu dữ liệu | Npgsql |
