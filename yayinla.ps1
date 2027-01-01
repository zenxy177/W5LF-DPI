# Yeni sürüm yayınlar: test eder, GitHub'ın bu commit'ten derlediği dosyayı indirir, kaynağını doğrular, imzalar ve yayınlar.
#   1. src\Version.cs içindeki sürüm numarasını artır, DEGISIKLIKLER.md'ye yeni bölümü yaz
#   2. Değişiklikleri commit'le ve gönder
#   3. .\yayinla.ps1
#
# İmza anahtarı %USERPROFILE%\.w5lf-dpi\imza.key dosyasındadır ve bu Windows hesabına kilitlidir.
#   .\yayinla.ps1 -AnahtarYedekle D:\yedek.txt   -> parolayla şifrelenmiş yedek alır
#   .\yayinla.ps1 -Hazirla                       -> bu bilgisayarda derleyip imzalar, yüklemez
#   .\yayinla.ps1 -VirusTotal 1.5.1               -> sonucu gördükten sonra sürüm sayfasına VirusTotal bağlantısını ekler
param([switch]$Hazirla, [string]$VirusTotal, [switch]$AnahtarOlustur, [string]$AnahtarYedekle, [string]$AnahtarYukle)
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

if ($VirusTotal) {
    $body = (gh release view "v$VirusTotal" --repo $repo --json body | ConvertFrom-Json).body
    if ($LASTEXITCODE) { throw 'Sürüm bulunamadı.' }
    if ($body -match 'virustotal\.com') { Write-Host 'Bağlantı zaten var.'; return }
    $digest = [regex]::Match($body, 'SHA-256: `([0-9a-f]{64})`').Groups[1].Value
    if (-not $digest) { throw 'Sürüm notunda SHA-256 yok.' }
    $notesFile = Join-Path ([IO.Path]::GetTempPath()) "w5lf-notlar-$VirusTotal.md"
    [IO.File]::WriteAllText($notesFile, "$($body.TrimEnd())`n`n[VirusTotal sonucu](https://www.virustotal.com/gui/file/$digest)`n")
    gh release edit "v$VirusTotal" --repo $repo --notes-file $notesFile
    if ($LASTEXITCODE) { throw 'Bağlantı eklenemedi.' }
    Remove-Item -LiteralPath $notesFile
    return
}

# GitHub'ın verilen commit'ten derlediği dosyayı indirir. Kaynak kanıtı tutmazsa durur.
function Get-GitHubBuild([string]$commit) {
    $limit = (Get-Date).AddMinutes(15); $run = $null
    while ($true) {
        $run = gh run list --repo $repo --workflow derle.yml --branch main --event push --commit $commit --limit 1 --json databaseId,status,conclusion | ConvertFrom-Json
        if ($run -and $run.status -eq 'completed') { break }
        if ((Get-Date) -gt $limit) { throw 'GitHub derlemesi 15 dakikada bitmedi.' }
        Start-Sleep 10
    }
    if ($run.conclusion -ne 'success') { throw "GitHub derlemesi başarısız: https://github.com/$repo/actions/runs/$($run.databaseId)" }
    $dir = Join-Path $root "dist\github\$($run.databaseId)"
    if (Test-Path $dir) { Remove-Item -LiteralPath $dir -Recurse }
    gh run download $run.databaseId --repo $repo --name W5LF-DPI --dir $dir
    if ($LASTEXITCODE) { throw 'GitHub derlemesi indirilemedi.' }
    $file = Join-Path $dir 'W5LF-DPI.exe'
    gh attestation verify $file --repo $repo --signer-workflow "$repo/.github/workflows/derle.yml" --source-digest $commit --source-ref refs/heads/main --deny-self-hosted-runners | Out-Host
    if ($LASTEXITCODE) { throw 'Dosyanın kaynak kanıtı doğrulanamadı.' }
    $file
}

# DEGISIKLIKLER.md içindeki sürüm bölümü.
function Get-Notes([string]$version) {
    $text = [IO.File]::ReadAllText((Join-Path $root 'DEGISIKLIKLER.md')).Replace("`r`n", "`n")
    $m = [regex]::Match($text, '(?ms)^## ' + [regex]::Escape($version) + '\n(.+?)(?=^## |\z)')
    if (-not $m.Success) { throw "DEGISIKLIKLER.md içinde $version bölümü yok." }
    $m.Groups[1].Value.Trim()
}

if (-not $Hazirla) {
    Push-Location $root
    try {
        if (git status --porcelain) { throw 'Commit edilmemiş değişiklik var.' }
        git fetch -q origin
        if ((git rev-parse HEAD) -ne (git rev-parse '@{u}')) { throw 'Son commit GitHub''a gönderilmemiş.' }
    } finally { Pop-Location }
}

& (Join-Path $root 'build.ps1') -Test
if ($Hazirla) {
    & (Join-Path $root 'build.ps1')
    $exe = Join-Path $root 'dist\W5LF DPI.exe'
} else {
    $commit = git -C $root rev-parse HEAD
    $exe = Get-GitHubBuild $commit
}
$v = [Reflection.AssemblyName]::GetAssemblyName($exe).Version
$version = "$($v.Major).$($v.Minor).$($v.Build)"

$notes = Get-Notes $version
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

$hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$notesFile = Join-Path $out 'notlar.md'
[IO.File]::WriteAllText($notesFile, @"
$notes

---

SHA-256: ``$hash``

Bu dosyayı GitHub, ``$($commit.Substring(0, 7))`` kodundan derledi. [Nasıl doğrulanır?](https://github.com/$repo/blob/main/SECURITY.md)
"@)

# Üç dosya da yüklenmeden sürüm görünmesin diye önce taslak oluşturulur.
gh release create "v$version" --repo $repo --draft --title "W5LF DPI $version" --target $commit --notes-file $notesFile (Join-Path $out 'W5LF-DPI.exe') (Join-Path $out 'surum.txt') (Join-Path $out 'surum.imza')
if ($LASTEXITCODE) { throw 'Sürüm oluşturulamadı.' }
gh release edit "v$version" --repo $repo --draft=false --latest
if ($LASTEXITCODE) { throw 'Sürüm yayına alınamadı.' }
Write-Host "Yayınlandı: https://github.com/$repo/releases/tag/v$version"
