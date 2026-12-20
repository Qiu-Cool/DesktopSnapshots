#requires -Version 7.4
# 只从构建输出挑选发行文件，不递归压缩正在使用的目录。
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dist = Join-Path $root 'dist'
$entry = Join-Path $dist '桌面快照.exe'
$version = (Get-Item -LiteralPath $entry).VersionInfo
$tag = "v$($version.FileMajorPart).$($version.FileMinorPart)"
$package = Join-Path $dist "DesktopSnapshots-$tag-win-x64.zip"
$files = [ordered]@{
    '桌面快照.exe' = $entry
    '浏览器网址采集拓展程序/manifest.json' = Join-Path $dist '浏览器网址采集拓展程序/manifest.json'
    '浏览器网址采集拓展程序/tabs.js' = Join-Path $dist '浏览器网址采集拓展程序/tabs.js'
    'VirtualDesktop-1.13.txt' = Join-Path $dist 'VirtualDesktop-1.13.txt'
    '使用说明.txt' = Join-Path $root 'docs/使用说明.txt'
}
$tmp = $package + '.tmp'
$archive = [IO.Compression.ZipFile]::Open($tmp,[IO.Compression.ZipArchiveMode]::Create)
try {
    [void]$archive.CreateEntry('DesktopSnapshots/快照存放处/')
    foreach ($name in $files.Keys) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$files[$name],"DesktopSnapshots/$name")
    }
} finally { $archive.Dispose() }
$check = [IO.Compression.ZipFile]::OpenRead($tmp)
try {
    if ($check.Entries.Count -ne ($files.Count + 1) -or !$check.GetEntry('DesktopSnapshots/快照存放处/')) { throw '包内文件数量不符' }
    foreach ($name in $files.Keys) {
        $stream = $check.GetEntry("DesktopSnapshots/$name").Open()
        try {
            if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $files[$name]).Hash) {
                throw "文件校验失败 $name"
            }
        } finally { $stream.Dispose() }
    }
} finally { $check.Dispose() }
[IO.File]::Move($tmp,$package,$true)
$hash = (Get-FileHash -LiteralPath $package).Hash.ToLowerInvariant()
"$hash  $(Split-Path $package -Leaf)" | Set-Content -LiteralPath "$package.sha256" -Encoding ascii
"$package  SHA256 $hash"
