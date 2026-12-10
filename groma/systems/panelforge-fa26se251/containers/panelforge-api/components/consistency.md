---
type: C4 Component
title: Kiểm tra nhất quán
status: stable
groma:
  id: consistency
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/Consistency/Commands/CheckPageVisualContinuity/CheckPageVisualContinuityCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Consistency/Commands/CheckPanelImageConsistency/CheckPanelImageConsistencyCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Consistency/Common/ConsistencyChecker.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Consistency/Models/ConsistencyDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ConsistencyRules/Models/ConsistencyRuleDtos.cs
      symbol: ConsistencyRuleDto
    - scanner: csharp
      file: src/PanelForge.Application/Features/ConsistencyRules/Common/ConsistencyRuleExtensions.cs
      symbol: ConsistencyRuleExtensions
    - scanner: csharp
      file: src/PanelForge.Application/Features/ConsistencyRules/Models/ConsistencyRuleRequests.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ConsistencyRules/Commands/CreateConsistencyRule/CreateConsistencyRuleCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ConsistencyRules/Commands/DeleteConsistencyRule/DeleteConsistencyRuleCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ConsistencyRules/Queries/GetConsistencyRuleById/GetConsistencyRuleByIdQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ConsistencyRules/Queries/GetConsistencyRules/GetConsistencyRulesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Consistency/Queries/GetVisualConsistencyReportQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IImageConsistencyService.cs
      symbol: IImageConsistencyService
    - scanner: csharp
      file: src/PanelForge.Application/Features/Consistency/Models/ImageConsistencyDtos.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/ImageConsistencyService.cs
      symbol: ImageConsistencyService
    - scanner: csharp
      file: src/PanelForge.Application/Features/Consistency/Commands/RunConsistencyCheckCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Consistency/Commands/RunVisualConsistencyCheckCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Consistency/Commands/TriageConsistencyFindingCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/ConsistencyRules/Commands/UpdateConsistencyRule/UpdateConsistencyRuleCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Consistency/Models/VisualConsistencyDtos.cs
description: So sánh kịch bản và hình ảnh với Story Bible, tạo và xử lý finding.
---

Kiểm tra theo luật và kiểm tra hình bằng AI vision; finding có lịch sử và được triage bởi người dùng.

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.Infrastructure/Services/ImageConsistencyService.cs](../../../../../../src/PanelForge.Infrastructure/Services/ImageConsistencyService.cs) | [src/PanelForge.Infrastructure/ExternalServices/AiClient.cs](../../../../../../src/PanelForge.Infrastructure/ExternalServices/AiClient.cs) | Yêu cầu so sánh hình | In-process |
