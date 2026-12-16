# Run the packaged WPF executable in a Framework process even under pwsh.
$ErrorActionPreference='Stop'
$root = Split-Path -Parent $PSScriptRoot
$fx = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$output = Join-Path $root 'build\ReleaseProbe.exe'
$exe = Join-Path $root 'dist\WeChatTaskAssistant.exe'
if (!(Test-Path -LiteralPath $exe)) {throw 'Build the portable app first.'}
& (Join-Path $fx 'csc.exe') /nologo /codepage:65001 /define:RELEASE_PROBE "/out:$output" "/r:$fx\WPF\PresentationFramework.dll" "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\System.Xaml.dll" (Join-Path $PSScriptRoot 'ReleaseProbe.cs')
if ($LASTEXITCODE -ne 0) {throw 'Release probe compilation failed.'}
& $output $exe
if ($LASTEXITCODE -ne 0) {throw 'Release probe failed.'}
