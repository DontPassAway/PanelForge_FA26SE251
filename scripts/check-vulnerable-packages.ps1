<#
.SYNOPSIS
  Luồng kiểm tra phụ thuộc BE (chạy trong CI): báo lỗi khi có gói NuGet (kể cả gián tiếp) mang lỗ hổng mức High/Critical.

.DESCRIPTION
  Dùng `dotnet list package --vulnerable --include-transitive --format json`. Sửa bằng cách nâng gói hoặc ghim bản vá
  ở project bị ảnh hưởng. Chỉ thêm ngoại lệ vào $ReviewedAdvisories khi đã rà và ghi lý do.

.EXAMPLE
  pwsh scripts/check-vulnerable-packages.ps1
#>
param(
  [string]$Solution = (Join-Path (Split-Path $PSScriptRoot -Parent) 'PanelForge.slnx'),
  [string[]]$FailOn = @('High', 'Critical')
)
$ErrorActionPreference = 'Stop'

# Advisory đã rà: URL → lý do. Hiện không có ngoại lệ.
$ReviewedAdvisories = @{}

$json = dotnet list $Solution package --vulnerable --include-transitive --format json
if ($LASTEXITCODE -ne 0) { Write-Error "dotnet list package lỗi (mã $LASTEXITCODE)"; exit 2 }
$report = ($json | Out-String) | ConvertFrom-Json

$blocking = @()
foreach ($project in $report.projects) {
  foreach ($fw in @($project.frameworks)) {
    if (-not $fw) { continue }
    foreach ($pkg in @($fw.topLevelPackages) + @($fw.transitivePackages)) {
      if (-not $pkg) { continue }
      foreach ($v in @($pkg.vulnerabilities)) {
        if (-not $v -or $FailOn -notcontains $v.severity) { continue }
        if ($ReviewedAdvisories.ContainsKey($v.advisoryurl)) { continue }
        $blocking += "{0,-8} {1} {2} ({3}) {4}" -f $v.severity, $pkg.id, $pkg.resolvedVersion, (Split-Path $project.path -Leaf), $v.advisoryurl
      }
    }
  }
}

if ($blocking.Count -gt 0) {
  Write-Host "✖ Kiểm phụ thuộc BE: $($blocking.Count) gói có lỗ hổng $($FailOn -join '/') chưa xử lý"
  $blocking | Sort-Object -Unique | ForEach-Object { Write-Host "  $_" }
  Write-Host "Nâng gói hoặc ghim bản vá trong .csproj bị ảnh hưởng; nếu không sửa được, rà rồi ghi ngoại lệ có lý do vào script này."
  exit 1
}
Write-Host "✔ Kiểm phụ thuộc BE: không có gói NuGet nào mang lỗ hổng $($FailOn -join '/')."
