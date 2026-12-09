---
type: C4 Component
title: Dựng ảnh trang
status: stable
groma:
  id: image-rendering
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IChapterExportRenderer.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IImageThumbnailer.cs
      symbol: IImageThumbnailer
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IPageLetteringCompositor.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Exports/SkiaChapterExportRenderer.cs
      symbol: SkiaChapterExportRenderer
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Exports/SkiaImageThumbnailer.cs
      symbol: SkiaImageThumbnailer
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Exports/SkiaPageLetteringCompositor.cs
  technology: SkiaSharp
description: Ghép chữ lên trang, dựng ảnh xuất bản chương và tạo thumbnail.
---

Dùng chung cho xuất file, xem trước, catalog đọc và trang Publisher.
