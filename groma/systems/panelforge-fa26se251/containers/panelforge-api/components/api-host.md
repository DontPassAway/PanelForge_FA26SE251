---
type: C4 Component
title: API host & pipeline request
status: stable
groma:
  id: api-host
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Common/CsvWriter.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Models/PagedResult.cs
      symbol: PagedResult
    - scanner: csharp
      file: src/PanelForge.Application/DependencyInjection.cs
      symbol: DependencyInjection
    - scanner: csharp
      file: src/PanelForge.Infrastructure/DependencyInjection.cs
      symbol: DependencyInjection
    - scanner: csharp
      file: src/PanelForge.Application/Common/Result.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/TransactionBehavior.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/AppConfigController.cs
    - scanner: csharp
      file: src/PanelForge.API/Common/ConcurrencyConflictFilter.cs
      symbol: ConcurrencyConflictFilter
    - scanner: csharp
      file: src/PanelForge.API/Common/ConflictResultExtensions.cs
      symbol: ConflictResultExtensions
    - scanner: csharp
      file: src/PanelForge.API/Common/MessageResponse.cs
      symbol: MessageResponse
    - scanner: csharp
      file: src/PanelForge.API/Program.cs
    - scanner: csharp
      file: src/PanelForge.API/Common/Attributes/ServiceKeyAuthAttribute.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/DbErrors.cs
      symbol: DbErrors
  technology: ASP.NET Core, MediatR
description: Khởi động ứng dụng, cấu hình xác thực, CORS, rate limit, Swagger và pipeline MediatR.
---

`Program.cs` nối các tầng lại (`AddApplication`, `AddInfrastructure`), đăng ký worker nền và map controller. Gồm các phần dùng chung cho mọi request: `Result`, `TransactionBehavior` (bọc command trong transaction), bộ lọc xung đột đồng thời (trả 409), `PagedResult`, CSV.
