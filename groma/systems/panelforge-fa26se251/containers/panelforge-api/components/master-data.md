---
type: C4 Component
title: Dữ liệu danh mục
status: stable
groma:
  id: master-data
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ElementTypes/Commands/CreateElementType/CreateElementTypeCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ExportPresets/Commands/CreateExportPreset/CreateExportPresetCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/PipelineTemplates/Commands/CreatePipelineTemplate/CreatePipelineTemplateCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ElementTypes/Commands/DeactivateElementType/DeactivateElementTypeCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ExportPresets/Commands/DeactivateExportPreset/DeactivateExportPresetCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/PipelineTemplates/Commands/DeactivatePipelineTemplate/DeactivatePipelineTemplateCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ElementTypes/Models/ElementTypeDtos.cs
      symbol: ElementTypeDto
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ElementTypes/Common/ElementTypeMasterDataExtensions.cs
      symbol: ElementTypeMasterDataExtensions
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ElementTypes/Models/ElementTypeRequests.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ExportPresets/Models/ExportPresetDtos.cs
      symbol: ExportPresetDto
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ExportPresets/Common/ExportPresetExtensions.cs
      symbol: ExportPresetExtensions
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ExportPresets/Models/ExportPresetRequests.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ElementTypes/Queries/GetElementTypeById/GetElementTypeByIdQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ElementTypes/Queries/GetElementTypes/GetElementTypesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ExportPresets/Queries/GetExportPresetById/GetExportPresetByIdQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ExportPresets/Queries/GetExportPresets/GetExportPresetsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/PipelineTemplates/Queries/GetPipelineTemplateById/GetPipelineTemplateByIdQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/PipelineTemplates/Queries/GetPipelineTemplates/GetPipelineTemplatesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/PipelineTemplates/Models/PipelineTemplateDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/PipelineTemplates/Common/PipelineTemplateExtensions.cs
      symbol: PipelineTemplateExtensions
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/PipelineTemplates/Models/PipelineTemplateRequests.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ElementTypes/Commands/UpdateElementType/UpdateElementTypeCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/ExportPresets/Commands/UpdateExportPreset/UpdateExportPresetCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/MasterData/PipelineTemplates/Commands/UpdatePipelineTemplate/UpdatePipelineTemplateCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/PipelineTemplatesController.cs
      symbol: PipelineTemplatesController
description: 'Danh mục dùng chung: loại element, template pipeline và các bảng tra cứu.'
---

Admin cấu hình các danh mục mà series và trang dùng lại, như template pipeline sản xuất.
