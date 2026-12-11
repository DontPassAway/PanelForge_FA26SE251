---
type: C4 Component
title: Link xem trước & phản hồi
status: stable
groma:
  id: preview-review
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/PreviewLinks/Commands/CreateChangeRequestFromFeedbackCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PreviewLinks/Commands/CreatePreviewLinkCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PreviewLinks/Queries/GetPreviewImageQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PreviewLinks/Queries/GetPreviewLinksQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PreviewLinks/Commands/OpenPreviewCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PreviewLinks/Models/PreviewDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PreviewLinks/Common/PreviewLinkRules.cs
      symbol: PreviewLinkRules
    - scanner: csharp
      file: src/PanelForge.Application/Features/PreviewLinks/Commands/RevokePreviewLinkCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PreviewLinks/Commands/SubmitPreviewFeedbackCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/PreviewLinks/Commands/TriagePreviewFeedbackCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/PreviewLinksController.cs
      symbol: PreviewLinksController
description: Link xem trước chương cho người ngoài và biến phản hồi thành yêu cầu sửa.
---


