---
type: C4 Container
title: PanelForge API
status: stable
groma:
  id: panelforge-api
  parent: panelforge-fa26se251
  technology: ASP.NET Core 9, MediatR, EF Core, Marten, SignalR
description: 'Web API chính: toàn bộ nghiệp vụ, phân quyền và lưu trữ.'
---

Một ứng dụng ASP.NET Core theo Clean Architecture: các project `PanelForge.API` (controller, hub, worker), `PanelForge.Application` (command/query MediatR), `PanelForge.Domain` (entity, event) và `PanelForge.Infrastructure` (EF Core, Marten, adapter dịch vụ ngoài) được build chung thành một tiến trình (cổng dev 5044).

Các thành phần dưới đây được chia theo tính năng: mỗi cái gồm controller, handler và adapter của tính năng đó. Model domain và tầng lưu trữ dùng chung nên đứng riêng.
