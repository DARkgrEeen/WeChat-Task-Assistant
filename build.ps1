param([switch]$Test,[switch]$Preview,[switch]$Library,[string]$Module,[switch]$WindowTest,[switch]$AiTest)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$compiler = Get-ChildItem -Path "$env:ProgramFiles\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe","$([Environment]::GetFolderPath('ProgramFilesX86'))\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
if (!$compiler) {throw 'Visual Studio 2022 Roslyn compiler required.'}
$fx = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$meta = Get-ChildItem -Path "$([Environment]::GetFolderPath('ProgramFilesX86'))\Windows Kits\10\UnionMetadata\10.*\Windows.winmd" | Sort-Object FullName -Descending | Select-Object -First 1
if (!$meta) {throw 'Windows 10 or 11 SDK required.'}
foreach($dir in 'build','dist'){if (!(Test-Path $dir)){New-Item -Type Directory $dir | Out-Null}}
$opts = @('/nologo','/noconfig','/nostdlib+','/codepage:65001','/langversion:latest','/optimize+','/platform:anycpu','/deterministic+',"/r:$($meta.FullName)")
foreach ($ref in ('mscorlib System System.Core System.Drawing System.Windows.Forms System.Xaml System.Runtime System.Runtime.InteropServices.WindowsRuntime System.Runtime.WindowsRuntime System.Security System.Runtime.Serialization System.Xml System.Xml.Linq System.Net.Http System.Web.Extensions System.Configuration System.Data System.IO System.IO.Compression System.Collections System.Threading.Tasks System.Numerics System.ObjectModel System.Net.Primitives WPF\WindowsBase WPF\PresentationCore WPF\PresentationFramework' -split ' ')){
  $opts += "/r:$fx\$ref.dll"
}
if ($Module){
  $files = @('src\Models.cs',"src\$Module.cs".Replace("Extraction.cs","Extractor.cs"))
  if ($Module -eq 'Matching'){ $files += 'src\Extractor.cs' }
  if ($Module -eq 'Capture'){ $files += 'src\CaptureGuard.cs','src\WindowFrame.cs' }
  if ($Test){
    $files += @("tests\$($Module)Tests.cs","build\Run$Module.cs")
    "class Run { [System.STAThread] static void Main() { WeChatTaskAssistant.$($Module)Tests.Run(); System.Console.WriteLine(""$Module OK""); } }" | Set-Content -LiteralPath "build\Run$Module.cs" -Encoding ASCII
    $opts += @('/target:exe',"/out:build\$Module.exe",'/win32manifest:src\app.manifest')
  }else{ $opts += @('/target:library',"/out:build\$Module.dll") }
} else {
  $files = @(Get-ChildItem 'src\*.cs' | ForEach-Object FullName)
  foreach($view in Get-ChildItem 'src\*.xaml'){ $opts+="/resource:$($view.FullName),$($view.Name)" }
  if ($Test -or $Preview -or $WindowTest -or $AiTest){
    $files += @(Get-ChildItem 'tests\*.cs' | ForEach-Object FullName)
    $opts += '/target:exe','/out:build\Verify.exe','/define:TESTS','/win32manifest:src\app.manifest'
  }elseif($Library){ $opts+='/target:library','/out:build\WeChatTaskAssistant.dll' }
  else{
    $opts += '/target:winexe','/out:dist\WeChatTaskAssistant.exe','/win32manifest:src\app.manifest'
    if (Test-Path 'src\WeChatTaskAssistant.ico'){ $opts+='/win32icon:src\WeChatTaskAssistant.ico' }
  }
}
& $compiler.FullName @opts @files
if ($LASTEXITCODE -ne 0) {throw 'Compile failed'}
if ($Test -or $Preview -or $WindowTest -or $AiTest) {
  if($Module){ & ".\build\$Module.exe" }
  elseif ($WindowTest){ & '.\build\Verify.exe' --window-test }
  elseif ($AiTest){ & '.\build\Verify.exe' --ai-test }
  elseif ($Preview){ & '.\build\Verify.exe' --preview }
  else{ & '.\build\Verify.exe' --test }
  if ($LASTEXITCODE -ne 0){throw "Tests failed. Exit $LASTEXITCODE"}
}
