---
type: C4 Component
title: Chương & ấn bản
status: stable
groma:
  id: chapters
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/ApproveChapter/ApproveChapterCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/ApproveEditionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/AssignEditionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Services/ChapterCastGate.cs
      symbol: ChapterCastGate
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Services/ChapterCastService.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/ChapterDetailDtoFactory.cs
      symbol: ChapterDetailDtoFactory
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Models/ChapterDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/ChapterEditGuard.cs
      symbol: ChapterEditGuard
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Models/ChapterEditionDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/ChapterLockGate.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Models/ChapterReviewDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/ChapterReviewRules.cs
      symbol: ChapterReviewRules
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/ChapterSnapshotBuilder.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Models/ChapterSnapshotDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/CreateChapter/CreateChapterCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/DeleteChapter/DeleteChapterCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/EditionWorkGuard.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/FinalArtwork.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/FreezeScript/FreezeScriptCommands.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetChapterById/GetChapterByIdQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetChapterCast/GetChapterCastQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetChapterCover/GetChapterCoverQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetChapterEditions/GetChapterEditionsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetChapterLockGate/GetChapterLockGateQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetChapterReadiness/GetChapterReadinessQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetChapterReviews/GetChapterReviewsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetChaptersBySeries/GetChaptersBySeriesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetChapterSnapshot/GetChapterSnapshotQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetChapterSnapshots/GetChapterSnapshotsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetEditionPageArt/GetEditionPageArtQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetMyEditionTasks/GetMyEditionTasksQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Progress/Queries/GetSeriesProgress/GetSeriesProgressQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Progress/Queries/GetSeriesReviewStats/GetSeriesReviewStatsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Progress/Queries/GetStageProgressByChapter/GetStageProgressByChapterQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetTranslationWorkspace/GetTranslationWorkspaceQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/HandOffChapter/HandOffChapterCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Services/IChapterCastGate.cs
      symbol: IChapterCastGate
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/LibreTranslateService.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/OpenEditionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/PageImageBuilder.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/PublishChapter/PublishChapterCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/PublishEditionByIdCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/PublishEditionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/RemoveTranslationElementCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/ReopenChapter/ReopenChapterCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/ReopenEditionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/ReviewEditionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/ScriptNotifications.cs
      symbol: ScriptNotifications
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/ScriptSubmitRules.cs
      symbol: ScriptSubmitRules
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/SetChapterCover/SetChapterCoverCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/SetChapterOutline/SetChapterOutlineCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Services/SpeakerResolver.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/TranslationGlossaryRules.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/UpdateChapter/UpdateChapterCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/UpsertTranslationElementCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/ChapterEditionsController.cs
      symbol: ChapterEditionsController
    - scanner: csharp
      file: src/PanelForge.API/Controllers/ChaptersController.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/TranslationsController.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/ArchiveChapter/ArchiveChapterCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/AssignEditionPagesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/AutoTranslateCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/CanJoinChapterStream/CanJoinChapterStreamQuery.cs
    - scanner: csharp
      file: src/PanelForge.API/Hubs/ChapterChangeBroadcastFilter.cs
      symbol: ChapterChangeBroadcastFilter
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/EditionBalloonRequests.cs
      symbol: EditionBalloonRequests
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetEditionPages/GetEditionPagesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Queries/GetEditionReadiness/GetEditionReadinessQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/HandOverEditionCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Hubs/ProductionHub.cs
      symbol: ProductionHub
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/PublisherHandoverNotifier.cs
      symbol: PublisherHandoverNotifier
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/RecallPageTranslationCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/RestoreChapter/RestoreChapterCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/ReviewPageTranslationCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/SendBackEditionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/SfxGloss.cs
      symbol: SfxGloss
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/SubmitPageTranslationCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Common/SubmittedScriptManifestBuilder.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/SuggestSfxCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Chapters/Commands/Editions/UnscheduleEditionCommand.cs
description: 'Vòng đời chương: tạo, nộp, duyệt, khoá, tiến độ và ấn bản ngôn ngữ.'
---

Editor duyệt chương; khi duyệt, kiểm tra nhất quán chạy tự động. Ấn bản dịch rẽ nhánh từ bản gốc và dùng LibreTranslate để gợi ý bản dịch.

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.Infrastructure/Services/LibreTranslateService.cs](../../../../../../src/PanelForge.Infrastructure/Services/LibreTranslateService.cs) | [LibreTranslate](../../../../../externals/libretranslate.md "libretranslate") | Dịch máy | HTTP |
| [src/PanelForge.Application/Features/Chapters/Commands/ApproveChapter/ApproveChapterCommand.cs](../../../../../../src/PanelForge.Application/Features/Chapters/Commands/ApproveChapter/ApproveChapterCommand.cs) | [src/PanelForge.Application/Features/Consistency/Common/ConsistencyChecker.cs](../../../../../../src/PanelForge.Application/Features/Consistency/Common/ConsistencyChecker.cs) | Chạy kiểm tra nhất quán | MediatR handler |
