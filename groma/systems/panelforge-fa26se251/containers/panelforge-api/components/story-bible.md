---
type: C4 Component
title: Story Bible
status: stable
groma:
  id: story-bible
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/AddBibleEntryRevision/AddBibleEntryRevisionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Common/BibleDetailsParser.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Models/BibleDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Models/BibleEntrySnapshot.cs
      symbol: BibleEntrySnapshot
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/DefineBibleEntry/BibleEntryStubDefinition.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/Glossary/BibleGlossaryCommands.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Common/BibleImageReader.cs
      symbol: BibleImageReader
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Common/BibleNotifications.cs
      symbol: BibleNotifications
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/CancelReplacementRevision/CancelReplacementRevisionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/ChapterCastInheritanceResolver.cs
      symbol: ChapterCastInheritanceResolver
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/ConceptComments/ConceptCommentCommands.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Common/ConceptCommentNotifications.cs
      symbol: ConceptCommentNotifications
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/ConfirmBibleEntryRevision/ConfirmBibleEntryRevisionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/CreateBibleEntry/CreateBibleEntryCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/DefineBibleEntry/DefineBibleEntryCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/DeleteBibleEntryRevision/DeleteBibleEntryRevisionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/EndorseBibleRevision/EndorseBibleRevisionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Queries/GetBibleConceptComments/GetBibleConceptCommentsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Queries/GetBibleDesignQueue/GetBibleDesignQueueQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Queries/GetBibleEntriesAtChapter/GetBibleEntriesAtChapterQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Queries/GetBibleEntryHistory/GetBibleEntryHistoryQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Queries/GetBibleEntryUsages/GetBibleEntryUsagesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Queries/GetBibleGlossary/GetBibleGlossaryQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Queries/GetBibleReferenceImage/GetBibleReferenceImageQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Queries/GetPanelBible/GetPanelBibleQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Queries/GetSeriesBible/GetSeriesBibleQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IChapterCastInheritanceResolver.cs
      symbol: IChapterCastInheritanceResolver
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/ReviewBibleEntryRevision/ReviewBibleEntryRevisionCommands.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/SetBibleEntryCrowd/SetBibleEntryCrowdCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/SetChapterCastRevision/SetChapterCastRevisionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/SubmitBibleConcept/SubmitBibleConceptCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/UploadBibleReferenceImage/UploadBibleReferenceImageCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/BibleController.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/AssignBibleDesign/AssignBibleDesignCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Common/BibleDesignItems.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Commands/SetChapterCastRevision/ChapterCastRevisionChange.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Queries/GetBibleWorkCells/GetBibleWorkCellsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Bible/Queries/PreviewChapterCastRevision/PreviewChapterCastRevisionQuery.cs
description: Hồ sơ nhân vật, địa điểm, đạo cụ cùng các revision và ảnh tham chiếu.
---

Bible là nguồn sự thật để kiểm tra nhất quán. Mỗi mục có revision theo khoảng chương, có thể khoá; chương kế thừa dàn nhân vật từ chương trước.
