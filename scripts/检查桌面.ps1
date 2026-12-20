#requires -Version 7.0
# 仅核对桌面接口与当前归属，不移动或切换，不读取窗口标题。
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$entry = Join-Path $root 'dist/桌面快照.exe'
$os = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
"系统 $($os.DisplayVersion) / $($os.CurrentBuild).$($os.UBR)"
$p = Start-Process -FilePath $entry -ArgumentList '--desktops' -WindowStyle Hidden -PassThru
if (!$p.WaitForExit(15000)) { throw '检查桌面超时' }
if ($p.ExitCode -ne 0) { throw '检查失败，请查看 .local/验证/desktops.txt' }
Get-Content -LiteralPath (Join-Path $root '.local/验证/desktops.txt') -Encoding utf8
