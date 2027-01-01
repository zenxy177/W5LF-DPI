# Yeni sürüm yayınlar: derler, test eder, imzalar ve GitHub'a yükler.
#   1. src\Version.cs içindeki sürüm numarasını artır
#   2. Değişiklikleri commit'le ve gönder
#   3. .\yayinla.ps1
#
# İmza anahtarı %USERPROFILE%\.w5lf-dpi\imza.key dosyasındadır ve bu Windows hesabına kilitlidir.
#   .\yayinla.ps1 -AnahtarYedekle D:\yedek.txt   -> parolayla şifrelenmiş yedek alır
#   .\yayinla.ps1 -Hazirla                       -> yalnızca imzalı dosyaları üretir, yüklemez
param([switch]$Hazirla, [switch]$AnahtarOlustur, [string]$AnahtarYedekle, [string]$AnahtarYukle)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
$root = $PSScriptRoot
$keyFile = Join-Path $env:USERPROFILE '.w5lf-dpi\imza.key'
$ec = [Security.Cryptography.CngKeyBlobFormat]

function Read-Key {
    if (-not (Test-Path $keyFile)) { throw "İmza anahtarı yok: $keyFile" }
    [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyFile), $null, 'CurrentUser')
}
function Save-Key([byte[]]$blob) {
    if (Test-Path $keyFile) { throw "Anahtar zaten var, üzerine yazılmaz: $keyFile" }
    New-Item -ItemType Directory -Force (Split-Path $keyFile) | Out-Null
    [IO.File]::WriteAllBytes($keyFile, [Security.Cryptography.ProtectedData]::Protect($blob, $null, 'CurrentUser'))
}
function Get-Aes([byte[]]$salt) {
    $pw = Read-Host 'Yedek parolası' -AsSecureString
    $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($pw))
    if ($plain.Length -lt 10) { throw 'Parola en az 10 karakter olmalı.' }
    $k = New-Object Security.Cryptography.Rfc2898DeriveBytes($plain, $salt, 600000, [Security.Cryptography.HashAlgorithmName]::SHA256)
    $aes = [Security.Cryptography.Aes]::Create(); $aes.Key = $k.GetBytes(32); $aes.IV = $k.GetBytes(16); $aes
}

if ($AnahtarOlustur) {
    $p = New-Object Security.Cryptography.CngKeyCreationParameters
    $p.ExportPolicy = 'AllowPlaintextExport'
    $k = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, $null, $p)
    Save-Key $k.Export($ec::EccPrivateBlob)
    Write-Host ('Açık anahtar: ' + [Convert]::ToBase64String($k.Export($ec::EccPublicBlob)))
    return
}
if ($AnahtarYedekle) {
    $salt = New-Object byte[] 16; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($salt)
    $blob = Read-Key; $enc = (Get-Aes $salt).CreateEncryptor().TransformFinalBlock($blob, 0, $blob.Length)
    [IO.File]::WriteAllText($AnahtarYedekle, [Convert]::ToBase64String($salt + $enc)); Write-Host "Yedeklendi: $AnahtarYedekle"
    return
}
if ($AnahtarYukle) {
    $all = [Convert]::FromBase64String([IO.File]::ReadAllText($AnahtarYukle))
    Save-Key ((Get-Aes $all[0..15]).CreateDecryptor().TransformFinalBlock($all, 16, $all.Length - 16)); Write-Host 'Anahtar geri yüklendi.'
    return
}

$source = [IO.File]::ReadAllText((Join-Path $root 'src\UpdateKey.cs'))
$repo = [regex]::Match($source, 'Repo = "([^"]+)"').Groups[1].Value
$public = [regex]::Match($source, 'Public = "([^"]+)"').Groups[1].Value

if (-not $Hazirla) {
    Push-Location $root
    try {
        if (git status --porcelain) { throw 'Commit edilmemiş değişiklik var.' }
        git fetch -q origin
        if ((git rev-parse HEAD) -ne (git rev-parse '@{u}')) { throw 'Son commit GitHub''a gönderilmemiş.' }
    } finally { Pop-Location }
}

& (Join-Path $root 'build.ps1') -Test
& (Join-Path $root 'build.ps1')
$exe = Join-Path $root 'dist\W5LF DPI.exe'
$v = [Reflection.AssemblyName]::GetAssemblyName($exe).Version
$version = "$($v.Major).$($v.Minor).$($v.Build)"

$out = Join-Path $root 'dist\yayin'
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item $exe (Join-Path $out 'W5LF-DPI.exe') -Force
$info = [Text.Encoding]::ASCII.GetBytes("W5LF DPI`n$version`n$((Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant())`n")
$key = [Security.Cryptography.CngKey]::Import((Read-Key), $ec::EccPrivateBlob)
if ([Convert]::ToBase64String($key.Export($ec::EccPublicBlob)) -ne $public) { throw 'İmza anahtarı programdaki açık anahtarla uyuşmuyor.' }
$sig = (New-Object Security.Cryptography.ECDsaCng $key).SignData($info, [Security.Cryptography.HashAlgorithmName]::SHA256)
[IO.File]::WriteAllBytes((Join-Path $out 'surum.txt'), $info)
[IO.File]::WriteAllText((Join-Path $out 'surum.imza'), [Convert]::ToBase64String($sig))
Write-Host "İmzalandı: $version"
if ($Hazirla) { return }

# Üç dosya da yüklenmeden sürüm görünmesin diye önce taslak oluşturulur.
gh release create "v$version" --repo $repo --draft --title "W5LF DPI $version" --generate-notes (Join-Path $out 'W5LF-DPI.exe') (Join-Path $out 'surum.txt') (Join-Path $out 'surum.imza')
if ($LASTEXITCODE) { throw 'Sürüm oluşturulamadı.' }
gh release edit "v$version" --repo $repo --draft=false --latest
if ($LASTEXITCODE) { throw 'Sürüm yayına alınamadı.' }
Write-Host "Yayınlandı: https://github.com/$repo/releases/tag/v$version"
