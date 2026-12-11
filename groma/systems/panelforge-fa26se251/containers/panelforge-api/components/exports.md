---
type: C4 Component
title: Xuất file
status: stable
groma:
  id: exports
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/Exports/Commands/CreateExportJobCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Exports/Models/ExportDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Exports/Commands/ExportJobCommands.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Exports/Queries/GetExportJobsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Exports/Common/OpenJsonExport.cs
      symbol: OpenJsonExport
    - scanner: csharp
      file: src/PanelForge.Application/Features/Exports/Commands/ProcessNextExportJobCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/ExportsController.cs
      symbol: ExportsController
    - scanner: csharp
      file: src/PanelForge.API/Common/ExportWorker.cs
      symbol: ExportWorker
description: Tạo job xuất chương và worker nền dựng file.
---

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.Application/Features/Exports/Commands/ProcessNextExportJobCommand.cs](../../../../../../src/PanelForge.Application/Features/Exports/Commands/ProcessNextExportJobCommand.cs) | [src/PanelForge.Infrastructure/Exports/SkiaChapterExportRenderer.cs](../../../../../../src/PanelForge.Infrastructure/Exports/SkiaChapterExportRenderer.cs) | Dựng file xuất | In-process |
