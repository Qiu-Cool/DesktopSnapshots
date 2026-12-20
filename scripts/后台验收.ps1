#requires -Version 7.4
# 默认只用虚构数据，指定只读探测才查看实际窗口，禁止在此触发移动测试。
param([switch]$只读探测)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
& (Join-Path $PSScriptRoot '构建.ps1')
$modes=@('check')
if($只读探测){$modes+=@('desktops','probe')}
foreach($mode in $modes){
 $p=Start-Process -FilePath (Join-Path $root 'dist\桌面快照.exe') -ArgumentList "--$mode" -WindowStyle Hidden -PassThru
 if(!$p.WaitForExit(30000)){throw "后台验证超时 $mode"}
 $log=Join-Path $root ".local\验证\$mode.txt"
 if(Test-Path -LiteralPath $log){Get-Content -LiteralPath $log -Encoding utf8}
 if($p.ExitCode -ne 0){throw "验证失败 $mode"}
}
