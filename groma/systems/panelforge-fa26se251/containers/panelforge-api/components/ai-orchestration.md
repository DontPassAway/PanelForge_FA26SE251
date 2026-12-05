---
type: C4 Component
title: Điều phối AI
status: stable
groma:
  id: ai-orchestration
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Models/AiAgentDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Models/AiAgentSettings.cs
      symbol: AiAgentSettings
    - scanner: csharp
      file: src/PanelForge.Infrastructure/ExternalServices/AiClient.cs
      symbol: AiClient
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Models/AiConfigDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Common/AiContentValidator.cs
      symbol: AiContentValidator
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Common/AiCredentials.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/AiKeyProtector.cs
      symbol: AiKeyProtector
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Models/AiProviderCredentialDtos.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/AiProviderValidator.cs
      symbol: AiProviderValidator
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Common/AiRunHelpers.cs
      symbol: AiRunHelpers
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Common/AiSnapshotBuilder.cs
      symbol: AiSnapshotBuilder
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiUsage/Models/AiUsageDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiUsage/Common/AiUsageFiltering.cs
      symbol: AiUsageFiltering
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/AiUsageService.cs
      symbol: AiUsageService
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Common/AiWorkflowFacts.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Common/AiWorkflowPolicy.cs
      symbol: AiWorkflowPolicy
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Queries/CanJoinRunStream/CanJoinRunStreamQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Queries/CompareRevisions/CompareRevisionsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Common/CopilotGate.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Commands/CreateAiProviderCredential/CreateAiProviderCredentialCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Commands/DeleteAiProviderCredential/DeleteAiProviderCredentialCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiUsage/Queries/ExportAiUsageRecords/ExportAiUsageRecordsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Queries/GetAgentContext/GetAgentContextQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Queries/GetAiProviderCredentials/GetAiProviderCredentialsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Queries/GetAiProviderModels/GetAiProviderModelsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Queries/GetRunHistory/GetAiRunHistoryQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiUsage/Queries/GetAiUsageRecords/GetAiUsageRecordsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiUsage/Queries/GetAiUsageReport/GetAiUsageReportQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Queries/GetContentRevisions/GetContentRevisionsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Queries/GetProvenanceReport/GetProvenanceReportQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Queries/GetRun/GetRunQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Queries/GetSuggestions/GetSuggestionsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Queries/GetWorkflowAvailability/GetWorkflowAvailabilityQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Queries/GetWorkspaceAiConfig/GetWorkspaceAiConfigQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IAiClient.cs
      symbol: IAiClient
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IAiKeyProtector.cs
      symbol: IAiKeyProtector
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IAiProviderValidator.cs
      symbol: IAiProviderValidator
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IAiStreamPublisher.cs
      symbol: IAiStreamPublisher
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IAiUsageService.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Commands/MarkStaleRuns/MarkStaleRunsCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Queries/GetProvenanceReport/ProductionHistory.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Commands/RecordAgentStep/RecordAgentStepCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Commands/ReviewSuggestion/ReviewSuggestionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Commands/RunBibleStubDraft/RunBibleStubDraftCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Commands/RunCopilot/RunCopilotCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Commands/RunNextLine/RunNextLineCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Commands/RunPublisherMetadata/RunPublisherMetadataCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Models/RunSnapshot.cs
      symbol: RunSnapshot
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Commands/RunThumbnail/RunThumbnailCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiAgents/Commands/RunWorkflow/RunWorkflowCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Commands/SetDefaultAiProvider/SetDefaultAiProviderCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Commands/SetWorkspaceAiImageProvider/SetWorkspaceAiImageProviderCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Commands/SetWorkspaceAiProvider/SetWorkspaceAiProviderCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Commands/TestAiProviderCredential/TestAiProviderCredentialCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Commands/UpdateAiProviderCredential/UpdateAiProviderCredentialCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Commands/UpdateWorkspaceAiConfig/UpdateWorkspaceAiConfigCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/AiAgentsController.cs
      symbol: AiAgentsController
    - scanner: csharp
      file: src/PanelForge.API/Common/AiRunSweeper.cs
      symbol: AiRunSweeper
    - scanner: csharp
      file: src/PanelForge.API/Hubs/AiStreamHub.cs
      symbol: AiStreamHub
    - scanner: csharp
      file: src/PanelForge.API/Services/AiStreamPublisher.cs
      symbol: AiStreamPublisher
    - scanner: csharp
      file: src/PanelForge.API/Controllers/InternalAiController.cs
      symbol: InternalAiController
    - scanner: csharp
      file: src/PanelForge.Infrastructure/ExternalServices/Translation/AdminAiTranslationKeys.cs
      symbol: AdminAiTranslationKeys
    - scanner: csharp
      file: src/PanelForge.API/Controllers/AdminTranslationProvidersController.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Common/AiContentLabel.cs
      symbol: AiContentLabel
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Models/AiImageDraftDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Common/AiImageDraftRules.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/AiImageDraftsController.cs
      symbol: AiImageDraftsController
    - scanner: csharp
      file: src/PanelForge.API/Common/AiImageDraftWorker.cs
      symbol: AiImageDraftWorker
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Common/AiImageModels.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Common/AiImageProvenanceRules.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Common/AiImageRegressionRunner.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Common/AiPromptBlocklist.cs
      symbol: AiPromptBlocklist
    - scanner: csharp
      file: src/PanelForge.Infrastructure/ExternalServices/Translation/AzureTranslationProvider.cs
      symbol: AzureTranslationProvider
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Commands/CleanupAiImageDraftFiles/CleanupAiImageDraftFilesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Commands/CreateAiImageDraft/CreateAiImageDraftCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Commands/DiscardAiImageDraft/DiscardAiImageDraftCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Commands/DownloadAiImageDraft/DownloadAiImageDraftCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Commands/DownloadAiImageDraftPage/DownloadAiImageDraftPageCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Commands/ExpireStaleAiImageDrafts/ExpireStaleAiImageDraftsCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Queries/GetAiImageDraftImage/GetAiImageDraftImageQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Queries/GetAiImageDraft/GetAiImageDraftQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Queries/GetAiImageUsage/GetAiImageUsageQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Queries/GetPanelAiVersionGraph/GetPanelAiVersionGraphQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Queries/ListPanelAiImageDrafts/ListPanelAiImageDraftsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Commands/ProcessNextAiImageDraft/ProcessNextAiImageDraftCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiConfig/Commands/SetAiImageBlockedTerms/SetAiImageBlockedTermsCommand.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/ExternalServices/Translation/StructuredTranslationProviders.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/ExternalServices/Translation/TranslationHttpProvider.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Translation/TranslationOrchestrator.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Translation/TranslationProviderAvailability.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Translation/TranslationProviderContracts.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Translation/TranslationProviderHealthCheck.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/TranslationSuggestionTokens.cs
      symbol: TranslationSuggestionTokens
    - scanner: csharp
      file: src/PanelForge.Application/Features/AiImages/Commands/UseAiImageDraft/UseAiImageDraftCommand.cs
description: Cấu hình AI theo workspace, gửi việc tới PanelForge AI, lưu gợi ý và chi phí sử dụng.
---

Lưu khoá AI đã mã hoá và kiểm tra hạn mức. Gửi copilot, sinh ảnh, so sánh hình và run multi-agent tới PanelForge AI; nhận lại từng bước qua endpoint nội bộ và đẩy tiến trình tới Frontend qua `AiStreamHub`. Gợi ý của AI chờ người dùng duyệt (AiSuggestion). Worker nền dọn run bị treo.

## Derived relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.Infrastructure/ExternalServices/AiClient.cs](../../../../../../src/PanelForge.Infrastructure/ExternalServices/AiClient.cs) | [src/PanelForge.AI/Program.cs](../../../../../../src/PanelForge.AI/Program.cs) | Calls HTTP endpoints: POST /copilot/:task, POST /images/generate, POST /runs, POST /vision/compare | csharp |
