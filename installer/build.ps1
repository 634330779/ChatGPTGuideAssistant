#requires -Version 5.1
[CmdletBinding()]
param(
    [ValidatePattern('^\d{1,5}\.\d{1,5}\.\d{1,5}$')]
    [string] $Version = '0.3.39',
    [string] $DotnetPath = 'dotnet',
    [string] $IsccPath
)

$ErrorActionPreference = 'Stop'
foreach ($component in $Version.Split('.')) {
    if ([int] $component -gt 65535) { throw 'Version components cannot exceed 65535.' }
}

if (-not $IsccPath) {
    $compiler = Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue
    if ($compiler) {
        $IsccPath = $compiler.Source
    } else {
        $IsccPath = @(
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
            "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
        ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    }
}
if (-not $IsccPath -or -not (Test-Path -LiteralPath $IsccPath -PathType Leaf)) {
    throw 'Install Inno Setup 6 or pass the path to ISCC.exe via -IsccPath.'
}

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $repo 'src\GuideApp\GuideApp.csproj'
$artifactDir = Join-Path $repo 'artifacts'
New-Item -ItemType Directory -Force -Path $artifactDir | Out-Null
$artifactDir = (Resolve-Path -LiteralPath $artifactDir).Path
$publishDir = Join-Path $artifactDir ('.publish-' + [guid]::NewGuid().ToString('N'))
$portableStaging = $publishDir + '.zip'
New-Item -ItemType Directory -Path $publishDir | Out-Null

try {
    & $DotnetPath publish $project --configuration Release --runtime win-x64 --self-contained true `
        --output $publishDir "-p:Version=$Version"
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }

    Copy-Item -LiteralPath (Join-Path $repo 'docs\QuickStart.md') -Destination $publishDir
    $script = Join-Path $PSScriptRoot 'GuideAssistant.iss'
    & $IsccPath /Qp "/DBuildVersion=$Version" "/DPublishDir=$publishDir" "/DArtifactDir=$artifactDir" $script
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)." }

    $name = "ChatGPTGuideAssistant-$Version-win-x64-setup.exe"
    $installer = Join-Path $artifactDir $name
    Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $publishDir
    $portable = Join-Path $artifactDir "ChatGPTGuideAssistant-$Version-win-x64-portable.zip"
    Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $portableStaging -CompressionLevel Optimal
    Move-Item -LiteralPath $portableStaging -Destination $portable -Force

    foreach ($artifact in @($installer, $portable)) {
        $name = [IO.Path]::GetFileName($artifact)
        $hash = (Get-FileHash -LiteralPath $artifact -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $name" | Set-Content -LiteralPath "$artifact.sha256" -Encoding Ascii
        Write-Output $artifact
        Write-Output "$artifact.sha256"
    }
} finally {
    if (Test-Path -LiteralPath $portableStaging -PathType Leaf) {
        Remove-Item -LiteralPath $portableStaging -Force
    }
    $resolvedPublish = (Resolve-Path -LiteralPath $publishDir).Path
    if ([IO.Path]::GetDirectoryName($resolvedPublish) -eq $artifactDir -and
        [IO.Path]::GetFileName($resolvedPublish) -match '^\.publish-[0-9a-f]{32}$' -and
        -not ((Get-Item -LiteralPath $resolvedPublish -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $resolvedPublish -Recurse -Force
    }
}
