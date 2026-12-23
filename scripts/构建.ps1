#requires -Version 7.4
# 使用 PowerShell 自带的 Roslyn，直接生成独立的 Windows 客户端。
$ErrorActionPreference='Stop'
$framework=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$root=Split-Path $PSScriptRoot
$target=Join-Path $root 'dist'
[void][IO.Directory]::CreateDirectory($target)
$refs=[Microsoft.CodeAnalysis.MetadataReference[]]@(
 foreach($name in 'mscorlib','Accessibility','System','System.Core','System.Xml','System.Drawing','System.Windows.Forms','Microsoft.CSharp','System.Runtime.Serialization','System.Security','WPF\PresentationCore','WPF\PresentationFramework','WPF\WindowsBase','System.Xaml'){
  [Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile((Join-Path $framework "$name.dll"))
 }
)
$trees=[Microsoft.CodeAnalysis.SyntaxTree[]]@(
 foreach($file in (Get-ChildItem (Join-Path $root 'src') -Recurse -Filter '*.cs' -File | Sort-Object FullName)){
  [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($file.FullName),$null,$file.FullName)
 }
)
$options=[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::WindowsApplication).WithPlatform([Microsoft.CodeAnalysis.Platform]::X64)
$compiler=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('DesktopSnapshots',$trees,$refs,$options)
$buffer=[IO.MemoryStream]::new()
$icon=[IO.File]::OpenRead((Join-Path $root 'assets/桌面快照.ico'))
try {
 $resources=$compiler.CreateDefaultWin32Resources($true,$false,$null,$icon)
 # 同一份源码同时进入发行目录和可执行文件，丢失时可离线修复。
 $embedded=[Microsoft.CodeAnalysis.ResourceDescription[]]@(
  foreach($name in 'manifest.json','tabs.js'){
   $source=Join-Path $root "src\Browser\$name"
   $open=[Func[IO.Stream]]({ [IO.File]::OpenRead($source) }.GetNewClosure())
   [Microsoft.CodeAnalysis.ResourceDescription]::new($name,$open,$false)
  }
 )
 $report=$compiler.Emit($buffer,$null,$null,$resources,$embedded)
} finally { $icon.Dispose() }
$report.Diagnostics | Where-Object {$_.Severity -in 'Error','Warning'} | ForEach-Object {$_.ToString()}
if(!$report.Success){throw '编译失败'}
$extension=Join-Path $target '浏览器网址采集拓展程序'
[void][IO.Directory]::CreateDirectory($extension)
foreach($name in 'manifest.json','tabs.js'){
 Copy-Item -LiteralPath (Join-Path $root "src\Browser\$name") -Destination $extension -Force
}
# 全新开发目录可直接运行扩展测试。已有配对交给客户端按原值修复。
$pair=Join-Path $extension 'pair.js'
if(!(Test-Path -LiteralPath $pair) -and !(Test-Path -LiteralPath (Join-Path $target '本机数据\浏览器配对.dat')) -and !(Test-Path -LiteralPath (Join-Path $target '快照存放处\浏览器配对.dat'))){
 $key=[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
 [IO.File]::WriteAllText($pair,"const pairKey = '$key';")
}
# 构建和测试期间保留旧进程，发布脚本在验收通过后交接。
$entry=Join-Path $target '桌面快照.exe'
$stage=Join-Path $target '桌面快照.new'
[IO.File]::WriteAllBytes($stage,$buffer.ToArray())
try {
 [IO.File]::Move($stage,$entry,$true)
}catch [IO.IOException], [UnauthorizedAccessException]{
 if(!(Test-Path -LiteralPath $entry)){throw}
 $old=Join-Path $root ".local\桌面快照-$([guid]::NewGuid()).exe"
 [void][IO.Directory]::CreateDirectory((Split-Path $old))
 Move-Item -LiteralPath $entry -Destination $old
 try { Move-Item -LiteralPath $stage -Destination $entry }
 catch { Move-Item -LiteralPath $old -Destination $entry; throw }
}
Copy-Item -LiteralPath (Join-Path $root 'docs\许可\VirtualDesktop-1.13.txt') -Destination $target -Force
'构建完成'
