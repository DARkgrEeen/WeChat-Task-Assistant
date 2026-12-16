$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$exe = (Resolve-Path -LiteralPath 'dist\WeChatTaskAssistant.exe').Path
$asm = [Reflection.Assembly]::LoadFrom($exe)
$app = New-Object Windows.Application
$app.ShutdownMode = 'OnExplicitShutdown'
$app.Resources = [Windows.Markup.XamlReader]::Load($asm.GetManifestResourceStream('Theme.xaml'))
$folder=Join-Path ([IO.Path]::GetTempPath()) ('wxtask-probe-'+[guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $folder
try{
 $file=Join-Path $folder 'hotkey.txt'
 [IO.File]::WriteAllText($file,([char]0x505C).ToString()+[char]0x7528)
 $storage = [WeChatTaskAssistant.Storage]::new([string]$folder)
 $type=$asm.GetType('WeChatTaskAssistant.Board')
 $flags = [Reflection.BindingFlags]'Instance,NonPublic,Public'
 $b = $type.GetConstructors($flags)[0].Invoke([object[]]@($storage))
 $window = $type.GetField('Home',$flags).GetValue($b)
 $window.ShowActivated = $false
 $window.Opacity = 0.0
 $window.ShowInTaskbar=$false
 $app.MainWindow = $window
 $type.GetMethod('Start',$flags).Invoke($b,@())
 $window.UpdateLayout()
 if(!$window.Content.FindName('Local') -or !$window.Content.FindName('Codex')){throw 'No mode choice'}
 $window.Content.FindName('Local').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 $window.UpdateLayout()
 if($window.Content.FindName('Keycap').Text -ne ([char]0x505C).ToString()+[char]0x7528){throw 'Disabled hotkey mismatch'}
 if($window.Content.FindName('Demo').ActualWidth -lt 20){throw 'No WPF layout'}
 $window.Content.FindName('EmptyHeader').Text
 $window.Hide()
 $type.GetMethod('Quit',$flags).Invoke($b,@())
 'Portable release initialized, laid out main window and shut down successfully'
}finally{
 if($null -ne $b){$b.Dispose()}
 if(Test-Path -LiteralPath $file){Remove-Item -LiteralPath $file}
 [IO.Directory]::Delete($folder,$false)
}
