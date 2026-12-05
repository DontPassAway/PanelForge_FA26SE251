---
type: C4 Component
title: Domain model
status: stable
groma:
  id: domain-model
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Domain/Common/AggregateRoot.cs
      symbol: AggregateRoot
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Ai/AiAgentStep.cs
      symbol: AiAgentStep
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/AiAgentType.cs
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Ai/AiProviderCredential.cs
      symbol: AiProviderCredential
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/AiRunStatus.cs
      symbol: AiRunStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Ai/AiSuggestion.cs
      symbol: AiSuggestion
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Ai/AiSuggestionDecision.cs
      symbol: AiSuggestionDecision
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/AiSuggestionStatus.cs
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Ai/AiUsageRecord.cs
      symbol: AiUsageRecord
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/AiUsageStatus.cs
      symbol: AiUsageStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Ai/AiWorkflowRun.cs
      symbol: AiWorkflowRun
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Assets/Asset.cs
      symbol: Asset
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Assets/AssetAccessLog.cs
      symbol: AssetAccessLog
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Assets/AssetReference.cs
      symbol: AssetReference
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workflow/Assignment.cs
      symbol: Assignment
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/AssignmentPriority.cs
      symbol: AssignmentPriority
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/AssignmentStatus.cs
      symbol: AssignmentStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Audit/AuditLog.cs
      symbol: AuditLog
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/AutoAssignMode.cs
      symbol: AutoAssignMode
    - scanner: csharp
      file: src/PanelForge.Domain/Common/BaseEntity.cs
      symbol: BaseEntity
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Bible/BibleConceptComment.cs
      symbol: BibleConceptComment
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Bible/BibleEntry.cs
      symbol: BibleEntry
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/BibleEntryCategory.cs
      symbol: BibleEntryCategory
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Bible/BibleEntryRevision.cs
      symbol: BibleEntryRevision
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Bible/BibleGlossaryTerm.cs
      symbol: BibleGlossaryTerm
    - scanner: csharp
      file: src/PanelForge.Domain/Common/BibleNameNormalizer.cs
      symbol: BibleNameNormalizer
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/BiblePriority.cs
      symbol: BiblePriority
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Bible/BibleRevisionEvent.cs
      symbol: BibleRevisionEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/BibleRevisionEventType.cs
      symbol: BibleRevisionEventType
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/BibleRevisionStatus.cs
      symbol: BibleRevisionStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workflow/ChangeRequest.cs
      symbol: ChangeRequest
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ChangeRequestLayer.cs
      symbol: ChangeRequestLayer
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ChangeRequestStatus.cs
      symbol: ChangeRequestStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/Chapter.cs
      symbol: Chapter
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ChapterBibleBinding.cs
      symbol: ChapterBibleBinding
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ChapterBibleBindingSource.cs
      symbol: ChapterBibleBindingSource
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ChapterEdition.cs
      symbol: ChapterEdition
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Payments/ChapterEntitlement.cs
      symbol: ChapterEntitlement
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ChapterReview.cs
      symbol: ChapterReview
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ChapterReviewAction.cs
      symbol: ChapterReviewAction
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ChapterScript.cs
      symbol: ChapterScript
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ChapterScriptWorkingCopy.cs
      symbol: ChapterScriptWorkingCopy
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ChapterSnapshot.cs
      symbol: ChapterSnapshot
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ChapterStatus.cs
      symbol: ChapterStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ChapterView.cs
      symbol: ChapterView
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ConsistencyFinding.cs
      symbol: ConsistencyFinding
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ConsistencyFindingEvent.cs
      symbol: ConsistencyFindingEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ConsistencyFindingSeverity.cs
      symbol: ConsistencyFindingSeverity
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ConsistencyFindingStatus.cs
      symbol: ConsistencyFindingStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ConsistencyRule.cs
      symbol: ConsistencyRule
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ContentLanguages.cs
      symbol: ContentLanguages
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ContentRevision.cs
      symbol: ContentRevision
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/EditionStatus.cs
      symbol: EditionStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Events/ElementAddedEvent.cs
      symbol: ElementAddedEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Events/ElementMovedEvent.cs
      symbol: ElementMovedEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Events/ElementOverflowAcknowledgedEvent.cs
      symbol: ElementOverflowAcknowledgedEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Events/ElementPanelReassignedEvent.cs
      symbol: ElementPanelReassignedEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Events/ElementReadingOrderSetEvent.cs
      symbol: ElementReadingOrderSetEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Events/ElementRemovedEvent.cs
      symbol: ElementRemovedEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Events/ElementRestoredEvent.cs
      symbol: ElementRestoredEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ElementState.cs
      symbol: ElementState
    - scanner: csharp
      file: src/PanelForge.Domain/Events/ElementStyleUpdatedEvent.cs
      symbol: ElementStyleUpdatedEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Events/ElementTextUpdatedEvent.cs
      symbol: ElementTextUpdatedEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Events/ElementTranslationUpdatedEvent.cs
      symbol: ElementTranslationUpdatedEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/MasterData/ElementTypeMasterData.cs
      symbol: ElementTypeMasterData
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Publishing/ExportJob.cs
      symbol: ExportJob
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ExportJobStatus.cs
      symbol: ExportJobStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/MasterData/ExportPreset.cs
      symbol: ExportPreset
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/FrameTemplate.cs
    - scanner: csharp
      file: src/PanelForge.Domain/Common/IAuditableEntity.cs
      symbol: IAuditableEntity
    - scanner: csharp
      file: src/PanelForge.Domain/Common/IDomainEvent.cs
      symbol: IDomainEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Models/IntraPageSceneBinding.cs
    - scanner: csharp
      file: src/PanelForge.Domain/Common/ISoftDelete.cs
      symbol: ISoftDelete
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/LayoutFormat.cs
      symbol: LayoutFormat
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/NarrationMode.cs
      symbol: NarrationMode
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workflow/Notification.cs
      symbol: Notification
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/NotificationType.cs
      symbol: NotificationType
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/Page.cs
      symbol: Page
    - scanner: csharp
      file: src/PanelForge.Domain/Events/PageCanvasUpdatedEvent.cs
      symbol: PageCanvasUpdatedEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Preview/PageComment.cs
      symbol: PageComment
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/PageCommentStatus.cs
      symbol: PageCommentStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Events/PageCreatedEvent.cs
      symbol: PageCreatedEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Events/PageDeletedEvent.cs
      symbol: PageDeletedEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/PageKeepOutZones.cs
      symbol: PageKeepOutZones
    - scanner: csharp
      file: src/PanelForge.Domain/Events/PageReorderedEvent.cs
      symbol: PageReorderedEvent
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/Panel.cs
      symbol: Panel
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/PanelBibleVariant.cs
      symbol: PanelBibleVariant
    - scanner: csharp
      file: src/PanelForge.Domain/Services/PanelOverlap.cs
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Payments/PaymentTransaction.cs
      symbol: PaymentTransaction
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/PaymentTransactionStatus.cs
      symbol: PaymentTransactionStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/PaymentTransactionType.cs
      symbol: PaymentTransactionType
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workflow/PipelineDefinition.cs
      symbol: PipelineDefinition
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workflow/PipelineStage.cs
      symbol: PipelineStage
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/MasterData/PipelineTemplate.cs
      symbol: PipelineTemplate
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/MasterData/PipelineTemplateStage.cs
      symbol: PipelineTemplateStage
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Preview/PreviewFeedback.cs
      symbol: PreviewFeedback
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/PreviewFeedbackStatus.cs
      symbol: PreviewFeedbackStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Preview/PreviewLink.cs
      symbol: PreviewLink
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Preview/PreviewLinkAccessLog.cs
      symbol: PreviewLinkAccessLog
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Identity/ProfileCoverPresets.cs
      symbol: ProfileCoverPresets
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ReaderLibraryItem.cs
      symbol: ReaderLibraryItem
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ReaderLibraryList.cs
      symbol: ReaderLibraryList
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ReaderReadingProgress.cs
      symbol: ReaderReadingProgress
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Payments/ReaderWallet.cs
      symbol: ReaderWallet
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ReadingDirection.cs
      symbol: ReadingDirection
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Identity/RefreshToken.cs
      symbol: RefreshToken
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/Scene.cs
      symbol: Scene
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ScriptComment.cs
      symbol: ScriptComment
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ScriptCommentResolution.cs
      symbol: ScriptCommentResolution
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ScriptLine.cs
      symbol: ScriptLine
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ScriptLineBibleLink.cs
      symbol: ScriptLineBibleLink
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ScriptLineKind.cs
      symbol: ScriptLineKind
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/ScriptStatus.cs
      symbol: ScriptStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/ScriptVersion.cs
      symbol: ScriptVersion
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/Series.cs
      symbol: Series
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Bible/SeriesBible.cs
      symbol: SeriesBible
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/SeriesImagePresets.cs
      symbol: SeriesImagePresets
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/SeriesMember.cs
      symbol: SeriesMember
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/SeriesPreset.cs
      symbol: SeriesPreset
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/SeriesRating.cs
      symbol: SeriesRating
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workflow/StageDependencies.cs
      symbol: StageDependencies
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workflow/StageProgress.cs
      symbol: StageProgress
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/StageProgressStatus.cs
      symbol: StageProgressStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workflow/StageTask.cs
      symbol: StageTask
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workflow/StageTaskLot.cs
      symbol: StageTaskLot
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/StageTaskLotStatus.cs
      symbol: StageTaskLotStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/StageTaskStatus.cs
      symbol: StageTaskStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workflow/StageTaskSubmission.cs
      symbol: StageTaskSubmission
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workflow/StageTransition.cs
      symbol: StageTransition
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workspaces/StudioWorkspace.cs
      symbol: StudioWorkspace
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workflow/Submission.cs
      symbol: Submission
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/SubmissionStatus.cs
      symbol: SubmissionStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/SystemRole.cs
      symbol: SystemRole
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/TextStyle.cs
      symbol: TextStyle
    - scanner: csharp
      file: src/PanelForge.Domain/Events/TranslationElementEvents.cs
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Content/TypographyPreset.cs
      symbol: TypographyPreset
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Identity/User.cs
      symbol: User
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Identity/UserRememberedDevice.cs
      symbol: UserRememberedDevice
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/WorkflowEntityType.cs
      symbol: WorkflowEntityType
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workspaces/WorkspaceAiConfig.cs
      symbol: WorkspaceAiConfig
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workspaces/WorkspaceAutomationSettings.cs
      symbol: WorkspaceAutomationSettings
    - scanner: csharp
      file: src/PanelForge.Domain/Entities/Workspaces/WorkspaceMember.cs
      symbol: WorkspaceMember
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/WorkspaceMemberStatus.cs
      symbol: WorkspaceMemberStatus
    - scanner: csharp
      file: src/PanelForge.Domain/Enums/WorkspaceRole.cs
      symbol: WorkspaceRole
  technology: C#
description: Entity, enum và domain event dùng chung cho mọi tính năng.
---

Series, Chapter, Page, Panel, ScriptLine, Bible, Assignment, ConsistencyFinding, Payment… cùng các quy tắc nhỏ nằm trên entity (soft delete, audit, aggregate root). Page là aggregate event-sourced: các event của nó được Marten lưu.
