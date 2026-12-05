---
type: C4 Component
title: Kịch bản
status: stable
groma:
  id: script
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Models/ChapterScriptDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Commands/SaveChapterScript/ChapterScriptSaver.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Scenes/Commands/CreateScene/CreateSceneCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Commands/CreateScriptLine/CreateScriptLineCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Scenes/Commands/DeleteScene/DeleteSceneCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Commands/DeleteScriptLine/DeleteScriptLineCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Scenes/Queries/GetSceneById/GetSceneByIdQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Scenes/Queries/GetScenesByChapter/GetScenesByChapterQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Queries/GetScriptRevision/GetScriptRevisionQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Scenes/Commands/ReorderScenes/ReorderScenesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Commands/ReorderScriptLines/ReorderScriptLinesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Commands/RestoreScriptRevision/RestoreScriptRevisionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Commands/RestoreScriptVersion/RestoreScriptVersionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Commands/SaveChapterScript/SaveChapterScriptCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Scenes/Common/SceneAssignmentGate.cs
      symbol: SceneAssignmentGate
    - scanner: csharp
      file: src/PanelForge.Application/Features/Scenes/Models/SceneDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Common/ScriptBibleRefs.cs
      symbol: ScriptBibleRefs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptComments/ScriptCommentFeatures.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Models/ScriptLineDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Common/ScriptLineRules.cs
      symbol: ScriptLineRules
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Common/ScriptStructureRules.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptVersions/ScriptVersionFeatures.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Commands/SaveChapterScript/SubmitChapterScriptCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Scenes/Commands/UpdateScene/UpdateSceneCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Commands/UpdateScriptLine/UpdateScriptLineCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/ScenesController.cs
      symbol: ScenesController
    - scanner: csharp
      file: src/PanelForge.API/Controllers/ScriptLinesController.cs
      symbol: ScriptLinesController
    - scanner: csharp
      file: src/PanelForge.Application/Features/ScriptLines/Commands/ScriptWorkingCopy/ScriptWorkingCopyCommands.cs
description: Dòng kịch bản, cảnh, bình luận và phiên bản kịch bản của chương.
---

Writer viết kịch bản theo cảnh và dòng thoại; dòng thoại gắn với panel và mục Bible.
