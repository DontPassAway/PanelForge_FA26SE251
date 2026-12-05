---
type: C4 Component
title: Tài nguyên ảnh
status: stable
groma:
  id: assets
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assets/Common/ArtworkWriteRules.cs
      symbol: ArtworkWriteRules
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assets/Models/AssetDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assets/Common/AssetRules.cs
      symbol: AssetRules
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/AssetStorageMigrator.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/DataProtectionAssetLinkSigner.cs
      symbol: DataProtectionAssetLinkSigner
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assets/Commands/DownloadAsset/DownloadAssetCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assets/Queries/GetPageArtwork/GetPageArtworkQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IAssetLinkSigner.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IAssetStorage.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assets/Commands/IssueArtworkAccessLink/IssueArtworkAccessLinkCommand.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/LocalAssetStorage.cs
      symbol: LocalAssetStorage
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/R2AssetStorage.cs
      symbol: R2AssetStorage
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assets/Commands/RestoreArtworkVersion/RestoreArtworkVersionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assets/Commands/UploadArtwork/UploadArtworkCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/AssetsController.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assets/Common/StorageQuota.cs
      symbol: StorageQuota
description: Tải lên, lưu trữ, tạo thumbnail và ký link tải ảnh artwork.
---

Lưu file trên ổ đĩa cục bộ (dev) hoặc Cloudflare R2; link tải được ký bằng Data Protection.

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.Infrastructure/Services/R2AssetStorage.cs](../../../../../../src/PanelForge.Infrastructure/Services/R2AssetStorage.cs) | [Cloudflare R2](../../../../../externals/cloudflare-r2.md "cloudflare-r2") | Lưu file ảnh | S3 API |
