# Common references for the native 64-bit WPF executable and its test harness.
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if(-not (Test-Path -LiteralPath "$fx\csc.exe")){throw "64-bit .NET Framework 4.8 required."}
$opts=@('/nologo','/utf8output','/codepage:65001','/platform:x64','/optimize+','/target:winexe','/win32icon:SerialScope.ico','/resource:Main.xaml,Main.xaml','/resource:About.xaml,About.xaml','/resource:Terminal.html,Terminal.html')
foreach($n in 'xterm.css','xterm.js','addon-fit.js','addon-search.js'){ $opts+="/resource:vendor\$n,$n" }
foreach($dll in 'System.Xaml','System.Runtime.Serialization','System.IO.Compression','System.Windows.Forms','System.Drawing','System.Web.Extensions','System.Security','System.Printing','ReachFramework') {
    if(Test-Path "$fx\WPF\$dll.dll"){$opts+="/r:$fx\WPF\$dll.dll"}else{$opts+="/r:$dll.dll"}
}
foreach($dll in 'WindowsBase','PresentationCore','PresentationFramework') { $opts+="/r:$fx\WPF\$dll.dll" }
foreach($n in 'Core','Wpf'){$opts+="/r:vendor\Microsoft.Web.WebView2.$n.dll"}
$src=(Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter '*.cs' | Where-Object { $_.Name -notlike '*Checks.cs' }).FullName
function Copy-TerminalDependencies([string]$directory){
    Copy-Item -Path "$PSScriptRoot\vendor\*.dll","$PSScriptRoot\THIRD-PARTY-NOTICES.txt","$PSScriptRoot\LICENSE" -Destination $directory -Force
}
