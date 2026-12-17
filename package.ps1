#Requires -Version 5.1
# Run .\package.ps1 or pin the release with .\package.ps1 -ExpectedVersion 2.7.0.0
[CmdletBinding()]
param([version]$ExpectedVersion)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Push-Location -LiteralPath $PSScriptRoot
try {
    $builder = Join-Path $PSScriptRoot 'build.ps1'
    & $builder -Test
    & $builder -Preview
    & $builder

    $dist = Join-Path $PSScriptRoot 'dist'
    $exe = Join-Path $dist 'WeChatTaskAssistant.exe'
    $assembly = [Reflection.AssemblyName]::GetAssemblyName($exe)
    $version = $assembly.Version
    $source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'src\Program.cs'))
    $declared = [regex]::Match($source, '(?m)^\s*\[assembly:\s*AssemblyVersion\("(\d+\.\d+\.\d+\.\d+)"\)\]')
    if (!$declared.Success -or $assembly.Name -cne 'WeChatTaskAssistant' -or
        $version -ne [version]$declared.Groups[1].Value -or
        ($ExpectedVersion -and $version -ne $ExpectedVersion)) {
        throw "Unexpected executable identity or version. Built $($assembly.Name) $version, declared $($declared.Groups[1].Value), requested $ExpectedVersion."
    }
    $tag = 'v' + $version.ToString(3)
    if ($version.Revision -gt 0) { $tag = 'v' + $version.ToString(4) }

    $readme = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'README.md'))
    $plain = $readme -replace '(?m)^[ \t]{0,3}#{1,6}[ \t]+', ''
    $plain = $plain -replace '(?m)^!\[.*\]\(docs/.+\)\r?\n', ''
    $plain = $plain -replace '\r?\n', [Environment]::NewLine
    if ([string]::IsNullOrWhiteSpace($plain)) { throw 'README.md is empty.' }
    $guide = Join-Path $dist '使用说明.txt'
    [IO.File]::WriteAllText($guide, $plain, [Text.UTF8Encoding]::new($true))
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'build\Tasks.png') -Destination (Join-Path $dist '示例界面.png') -Force

    # Explicit allowlist. Never bundle the rest of dist, screenshots or user data.
    $files = [ordered]@{ 'WeChatTaskAssistant.exe' = $exe; '使用说明.txt' = $guide; 'LICENSE' = (Join-Path $PSScriptRoot 'LICENSE') }
    $archivePath = Join-Path $dist '微信任务助手-Windows-便携版.zip'
    $memory = [IO.MemoryStream]::new()
    try {
        $zip = [IO.Compression.ZipArchive]::new($memory, [IO.Compression.ZipArchiveMode]::Create, $true, [Text.Encoding]::UTF8)
        try {
            foreach ($name in $files.Keys) {
                $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
                # A fixed ZIP timestamp makes identical rebuilds reproducible.
                $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                $stream = $entry.Open()
                try {
                    $bytes = [IO.File]::ReadAllBytes($files[$name])
                    $stream.Write($bytes, 0, $bytes.Length)
                } finally { $stream.Dispose() }
            }
        } finally { $zip.Dispose() }

        # Reopen the completed archive and verify names, lengths and exact content.
        $memory.Position = 0
        $zip = [IO.Compression.ZipArchive]::new($memory, [IO.Compression.ZipArchiveMode]::Read, $true, [Text.Encoding]::UTF8)
        try {
            if ($zip.Entries.Count -ne $files.Count) { throw 'Unexpected ZIP entry count.' }
            foreach ($name in $files.Keys) {
                $entry = $zip.GetEntry($name)
                $bytes = [IO.File]::ReadAllBytes($files[$name])
                if (!$entry -or $entry.FullName -cne $name -or $entry.Length -ne $bytes.Length) {
                    throw "Missing or invalid ZIP entry $name."
                }
                $stream = $entry.Open()
                $copy = [IO.MemoryStream]::new()
                try {
                    $stream.CopyTo($copy)
                    if ([Convert]::ToBase64String($copy.ToArray()) -cne [Convert]::ToBase64String($bytes)) {
                        throw "ZIP entry $name differs from the distribution file."
                    }
                } finally { $copy.Dispose(); $stream.Dispose() }
            }
        } finally { $zip.Dispose() }
        $memory.Position = 0
        $expectedHash = (Get-FileHash -InputStream $memory -Algorithm SHA256).Hash
        [IO.File]::WriteAllBytes($archivePath, $memory.ToArray())
    } finally { $memory.Dispose() }

    $release = Join-Path (Join-Path $PSScriptRoot 'releases') $tag
    [void][IO.Directory]::CreateDirectory($release)
    $releasePath = Join-Path $release "WeChatTaskAssistant-Windows-$tag.zip"
    Copy-Item -LiteralPath $archivePath -Destination $releasePath -Force
    foreach ($path in @($archivePath, $releasePath)) {
        $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        if ($hash -cne $expectedHash) { throw "ZIP verification failed for $path." }
        Write-Output "SHA256  $hash  $path"
    }
    $checksum = $expectedHash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($releasePath) + "`n"
    [IO.File]::WriteAllText("$releasePath.sha256", $checksum, [Text.Encoding]::ASCII)
    if ([IO.File]::ReadAllText("$releasePath.sha256") -cne $checksum) { throw 'Checksum file verification failed.' }
    Write-Output "Verified WeChatTaskAssistant $version"
} finally { Pop-Location }
