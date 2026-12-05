---
type: C4 Component
title: Phát hành & catalog đọc
status: stable
groma:
  id: publishing
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/Publisher/Monetization/ChapterManage.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Catalog/ChapterReadAccess.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Publisher/Queries/GetPublisherChapters/GetPublisherChaptersQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Publisher/Queries/GetPublisherRevenue/GetPublisherRevenueQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Publisher/Queries/GetPublisherSeriesDetail/GetPublisherSeriesDetailQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Publisher/Queries/GetPublisherSeries/GetPublisherSeriesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Publisher/Queries/GetPublisherWorkspaces/GetPublisherWorkspacesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Catalog/PublicCatalogQueries.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Catalog/PublicReaderQueries.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Publisher/Models/PublisherDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Catalog/RecordChapterViewCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Publisher/Monetization/SeriesInsights.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Publisher/Monetization/SeriesSettingsAndRatings.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/CatalogController.cs
      symbol: CatalogController
    - scanner: csharp
      file: src/PanelForge.API/Controllers/PublisherController.cs
      symbol: PublisherController
    - scanner: csharp
      file: src/PanelForge.API/Controllers/PublisherMonetizationController.cs
      symbol: PublisherMonetizationController
    - scanner: csharp
      file: src/PanelForge.API/Controllers/SeriesRatingsController.cs
      symbol: SeriesRatingsController
    - scanner: csharp
      file: src/PanelForge.Application/Features/Readership/ChapterRatings.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/ChapterRatingsController.cs
      symbol: ChapterRatingsController
    - scanner: csharp
      file: src/PanelForge.Application/Features/Publisher/Localization/EditionMetadata.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Readership/FlushReadHeartbeatsCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Readership/GetReadershipDashboardQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IReadHeartbeatBuffer.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Readership/ReadershipMetrics.cs
      symbol: ReadershipMetrics
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/ReadHeartbeatBuffer.cs
      symbol: ReadHeartbeatBuffer
    - scanner: csharp
      file: src/PanelForge.API/Common/ReadHeartbeatFlushWorker.cs
      symbol: ReadHeartbeatFlushWorker
    - scanner: csharp
      file: src/PanelForge.API/Common/ReadHeartbeatRateLimit.cs
      symbol: ReadHeartbeatRateLimit
    - scanner: csharp
      file: src/PanelForge.Application/Features/Readership/RecordReadHeartbeatCommand.cs
description: Màn hình Publisher (phát hành, kiếm tiền, doanh thu) và catalog công khai cho Reader.
---
