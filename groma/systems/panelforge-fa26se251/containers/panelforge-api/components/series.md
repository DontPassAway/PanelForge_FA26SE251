---
type: C4 Component
title: Series & pipeline
status: stable
groma:
  id: series
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesPipeline/Commands/AddPipelineStage/AddPipelineStageCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesMembers/Commands/AddSeriesMember/AddSeriesMemberCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesMembers/Models/AddSeriesMemberRequest.cs
      symbol: AddSeriesMemberRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Commands/CreateSeries/CreateSeriesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesPipeline/Commands/DeletePipelineStage/DeletePipelineStageCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Commands/DeleteSeries/DeleteSeriesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Queries/GetSeriesById/GetSeriesByIdQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesMembers/Queries/GetSeriesCandidates/GetSeriesCandidatesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Queries/GetSeriesCover/GetSeriesCoverQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Queries/GetSeriesImage/GetSeriesImageQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Queries/GetSeriesList/GetSeriesListQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesMembers/Queries/GetSeriesMembers/GetSeriesMembersQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesPipeline/Queries/GetSeriesPipeline/GetSeriesPipelineQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesMembers/Commands/RemoveSeriesMember/RemoveSeriesMemberCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesPipeline/Commands/ReorderPipelineStages/ReorderPipelineStagesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesMembers/Models/SeriesCandidateDto.cs
      symbol: SeriesCandidateDto
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Models/SeriesDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesMembers/Models/SeriesMemberDto.cs
      symbol: SeriesMemberDto
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesPipeline/Models/SeriesPipelineDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Common/SeriesPipelineFactory.cs
      symbol: SeriesPipelineFactory
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesPipeline/Common/SeriesPipelineStore.cs
      symbol: SeriesPipelineStore
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesMembers/Common/SeriesRoles.cs
      symbol: SeriesRoles
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Commands/SetSeriesCover/SetSeriesCoverCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Commands/SetSeriesImage/SetSeriesImageCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Commands/SetSeriesStoryArc/SetSeriesStoryArcCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesPipeline/Commands/UpdatePipelineStage/UpdatePipelineStageCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Commands/UpdateSeries/UpdateSeriesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/Commands/UpdateSeriesLanguages/UpdateSeriesLanguagesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesMembers/Commands/UpdateSeriesMemberRole/UpdateSeriesMemberRoleCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesMembers/Models/UpdateSeriesMemberRoleRequest.cs
      symbol: UpdateSeriesMemberRoleRequest
    - scanner: csharp
      file: src/PanelForge.API/Controllers/SeriesController.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/SeriesMembersController.cs
      symbol: SeriesMembersController
    - scanner: csharp
      file: src/PanelForge.API/Controllers/SeriesPipelineController.cs
      symbol: SeriesPipelineController
    - scanner: csharp
      file: src/PanelForge.Application/Features/SeriesPipeline/Common/AiImageStageRules.cs
      symbol: AiImageStageRules
    - scanner: csharp
      file: src/PanelForge.Application/Features/Series/TranslationConfig/SeriesTranslationSettings.cs
description: Quản lý series, thành viên series và pipeline công đoạn sản xuất.
---

Mỗi series có pipeline công đoạn (Pencil, Ink, Letter…) có thể bật/tắt; thành viên series quyết định ai làm công đoạn nào.
