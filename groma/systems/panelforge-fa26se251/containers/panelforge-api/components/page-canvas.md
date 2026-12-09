---
type: C4 Component
title: Trang & khung tranh
status: stable
groma:
  id: page-canvas
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Commands/AcknowledgeOverflow/AcknowledgeOverflowCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Commands/AddElement/AddElementCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Commands/AddElement/AddElementCommandHandler.cs
      symbol: AddElementCommandHandler
    - scanner: csharp
      file: src/PanelForge.Application/Features/FrameTemplates/Commands/ApplyFrameTemplate/ApplyFrameTemplateCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Panels/Commands/AssignPanelScene/AssignPanelSceneCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Panels/Commands/AssignPanelScriptLines/AssignPanelScriptLinesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Panels/Commands/AutoAssignScriptLines/AutoAssignScriptLinesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Common/BalloonFitRules.cs
      symbol: BalloonFitRules
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Queries/ComparePageVersions/ComparePageVersionsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PageComments/Commands/ConvertPageCommentToRework/ConvertPageCommentToReworkCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/FrameTemplates/Commands/CreateFrameTemplate/CreateFrameTemplateCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Commands/CreatePage/CreatePageCommand.cs
      symbol: CreatePageCommand
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Commands/CreatePage/CreatePageCommandHandler.cs
      symbol: CreatePageCommandHandler
    - scanner: csharp
      file: src/PanelForge.Application/Features/PageComments/Commands/CreatePageComment/CreatePageCommentCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Panels/Commands/CreatePanel/CreatePanelCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TypographyPresets/Commands/CreateTypographyPreset/CreateTypographyPresetCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/FrameTemplates/Commands/DeleteFrameTemplate/DeleteFrameTemplateCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Commands/DeletePage/DeletePageCommand.cs
      symbol: DeletePageCommand
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Commands/DeletePage/DeletePageCommandHandler.cs
      symbol: DeletePageCommandHandler
    - scanner: csharp
      file: src/PanelForge.Application/Features/Panels/Commands/DeletePanel/DeletePanelCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TypographyPresets/Commands/DeleteTypographyPreset/DeleteTypographyPresetCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/FrameTemplates/Models/FrameTemplateDtos.cs
      symbol: FrameTemplateDto
    - scanner: csharp
      file: src/PanelForge.Application/Features/FrameTemplates/Queries/GetFrameTemplates/GetFrameTemplatesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Queries/GetKeepOutZones/GetKeepOutZonesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Queries/GetPageById/GetPageByIdQuery.cs
      symbol: GetPageByIdQuery
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Queries/GetPageById/GetPageByIdQueryHandler.cs
      symbol: GetPageByIdQueryHandler
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Queries/GetPageHierarchy/GetPageHierarchyQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Queries/GetPageHistory/GetPageHistoryQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Queries/GetPagesByChapter/GetPagesByChapterQuery.cs
      symbol: GetPagesByChapterQuery
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Queries/GetPagesByChapter/GetPagesByChapterQueryHandler.cs
      symbol: GetPagesByChapterQueryHandler
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Queries/GetPageSnapshot/GetPageSnapshotQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Queries/GetPageSnapshot/GetPageSnapshotQueryHandler.cs
      symbol: GetPageSnapshotQueryHandler
    - scanner: csharp
      file: src/PanelForge.Application/Features/Panels/Queries/GetPanelById/GetPanelByIdQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Panels/Queries/GetPanelsByPage/GetPanelsByPageQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PageComments/Queries/GetSeriesPageComments/GetSeriesPageCommentsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TypographyPresets/Queries/GetTypographyPresetById/GetTypographyPresetByIdQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TypographyPresets/Queries/GetTypographyPresets/GetTypographyPresetsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IPanelSplitter.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Models/KeepOutZoneDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Common/LetteringPageAnalysis.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Common/LetteringWarningRules.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Commands/MoveElement/MoveElementCommand.cs
      symbol: MoveElementCommand
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Commands/MoveElement/MoveElementCommandHandler.cs
      symbol: MoveElementCommandHandler
    - scanner: csharp
      file: src/PanelForge.Infrastructure/ExternalServices/OpenCvPanelSplitter.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PageComments/Models/PageCommentDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PageComments/Common/PageCommentMapper.cs
      symbol: PageCommentMapper
    - scanner: csharp
      file: src/PanelForge.Application/Features/PageComments/Common/PageCommentNotifications.cs
      symbol: PageCommentNotifications
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Models/PageDto.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Panels/Services/PageLayoutReplacer.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Common/PageOrdering.cs
      symbol: PageOrdering
    - scanner: csharp
      file: src/PanelForge.Application/Features/Panels/Models/PanelDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Commands/RemoveElement/RemoveElementCommand.cs
      symbol: RemoveElementCommand
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Commands/RemoveElement/RemoveElementCommandHandler.cs
      symbol: RemoveElementCommandHandler
    - scanner: csharp
      file: src/PanelForge.Application/Features/PageComments/Commands/ReopenPageComment/ReopenPageCommentCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Commands/ReorderPage/ReorderPageCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Commands/ReplaceKeepOutZones/ReplaceKeepOutZonesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Panels/Commands/ReplacePageLayout/ReplacePageLayoutCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PageComments/Commands/ResolvePageComment/ResolvePageCommentCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Commands/RestorePageVersion/RestorePageVersionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Commands/SetReadingOrder/SetReadingOrderCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Queries/SplitArtwork/SplitArtworkQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Commands/TogglePageContentReady/TogglePageContentReadyCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TypographyPresets/Models/TypographyPresetDto.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TypographyPresets/Models/TypographyPresetRequests.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Commands/UpdateCanvasSettings/UpdateCanvasSettingsCommand.cs
      symbol: UpdateCanvasSettingsCommand
    - scanner: csharp
      file: src/PanelForge.Application/Features/Pages/Commands/UpdateCanvasSettings/UpdateCanvasSettingsCommandHandler.cs
      symbol: UpdateCanvasSettingsCommandHandler
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Commands/UpdateElementStyle/UpdateElementStyleCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/CanvasElements/Commands/UpdateElementText/UpdateElementTextCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Panels/Commands/UpdatePanelCoordinates/UpdatePanelCoordinatesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TypographyPresets/Commands/UpdateTypographyPreset/UpdateTypographyPresetCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/ElementsController.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/FrameTemplatesController.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/PageCommentsController.cs
      symbol: PageCommentsController
    - scanner: csharp
      file: src/PanelForge.API/Controllers/PagesController.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/PanelsController.cs
      symbol: PanelsController
    - scanner: python
      file: src/PanelForge.PanelSplitter/app.py
    - scanner: csharp
      file: src/PanelForge.Application/Features/Fonts/FontCatalogDtos.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/FontsController.cs
      symbol: FontsController
    - scanner: csharp
      file: src/PanelForge.Application/Features/Fonts/GetFontCatalogQuery.cs
  technology: OpenCvSharp
description: Trang, panel, element trên canvas, template khung, preset chữ và bình luận trang.
---

Artist và Letterer làm việc trên canvas của trang. Tách panel/bong bóng thoại từ ảnh trang bằng OpenCV chạy ngay trong tiến trình (`OpenCvPanelSplitter`); `PanelForge.PanelSplitter/app.py` là bản Python gốc chỉ giữ để đối chiếu thuật toán, không triển khai.
