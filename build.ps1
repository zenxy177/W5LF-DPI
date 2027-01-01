# W5LF DPI derleme betiği. Windows'un içindeki C# derleyicisini kullanır.
#   .\build.ps1          -> dist\W5LF DPI.exe
#   .\build.ps1 -Test    -> testleri derler ve çalıştırır
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null

$refs = 'System.dll', 'System.Core.dll', 'System.Net.Http.dll', 'System.ServiceProcess.dll', 'System.Web.Extensions.dll', 'System.Xaml.dll',
        'System.Drawing.dll', 'System.Windows.Forms.dll', 'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll'
$common = @('/nologo', '/optimize+', '/warn:3', '/codepage:65001', '/platform:anycpu', '/unsafe')
$common += $refs | ForEach-Object { '/reference:' + (Join-Path $fw $_) }
$src = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object FullName

if ($Test) {
    $out = Join-Path $dist 'tests.exe'
    $files = @($src | Where-Object { (Split-Path $_ -Leaf) -notin 'Program.cs', 'Panel.cs' }) + (Get-ChildItem (Join-Path $root 'tests') -Filter *.cs).FullName
    & $csc @common '/target:exe' "/out:$out" @files
    if ($LASTEXITCODE) { throw 'Testler derlenemedi.' }
    & $out
    if ($LASTEXITCODE) { throw 'Testler başarısız.' }
    return
}

$icon = Join-Path $root 'assets\w5lf.ico'
$out = Join-Path $dist 'W5LF DPI.exe'
& $csc @common '/target:winexe' "/out:$out" "/win32icon:$icon" "/win32manifest:$(Join-Path $root 'src\app.manifest')" `
    "/resource:$(Join-Path $root 'src\Panel.xaml'),Panel.xaml" "/resource:$icon,w5lf.ico" @src
if ($LASTEXITCODE) { throw 'Program derlenemedi.' }
Write-Host "Hazır: $out"
