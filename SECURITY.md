# Güvenlik

Bu belge W5LF DPI'ın bilgisayarında ne yaptığını, neye dokunmadığını ve indirdiğin dosyayı nasıl denetleyeceğini anlatır.
Programın bütün kaynak kodu bu depodadır.

## Dosyanı doğrula

**Programın içinden:** Panelde **Güvenlik** sayfasını aç ve **Dosyayı doğrula**'ya bas. Program kendi SHA-256 değerini, bu depodaki imzalı sürüm bilgisiyle karşılaştırır.

**Programı hiç açmadan:** Sahte bir program kendine "doğrulandı" diyebilir, bu yüzden en sağlam yol budur. PowerShell'de çalıştır:

```powershell
Get-FileHash "$env:USERPROFILE\Downloads\W5LF-DPI.exe" -Algorithm SHA256
```

Çıkan değer, [son sürümdeki](https://github.com/zenxy177/W5LF-DPI/releases/latest) `surum.txt` dosyasının üçüncü satırıyla aynı olmalıdır (büyük/küçük harf fark etmez).
Farklıysa dosyayı açma, sil ve yeniden indir. Programı yalnızca bu depodan indir.

**Hangi koddan derlendiğini gör:** 1.5.1 ve sonrasındaki dosyaları GitHub'ın sunucusu, bu depodaki koddan [herkese açık kayıtla](https://github.com/zenxy177/W5LF-DPI/actions/workflows/derle.yml) derler ve dosyaya bir kaynak kanıtı ekler. [GitHub CLI](https://cli.github.com) ile denetleyebilirsin:

```powershell
gh attestation verify "$env:USERPROFILE\Downloads\W5LF-DPI.exe" --repo zenxy177/W5LF-DPI
```

Bu kanıt, dosyanın bu depodaki koddan çıktığını gösterir. Kodun hatasız olduğu anlamına gelmez.

## Windows neden uyarabilir?

- **"Bilinmeyen yayıncı" / SmartScreen:** Programın ücretli bir kod imzalama sertifikası yok. Windows bu yüzden yayıncıyı tanımaz.
- **Virüs programları:** W5LF DPI bir Windows hizmeti kurar, DNS kuralı ekler ve bağlantıları böler. Bazı virüs programları bu davranışları şüpheli bulabilir.

Uyarı alırsan virüs korumanı kapatma ve dosyayı hemen istisnaya ekleme. Önce yukarıdaki gibi doğrula, emin olamazsan kurma.
Yanlış alarm olduğunu düşünüyorsan dosyayı virüs programının üreticisine bildirebilirsin
([Microsoft Defender](https://www.microsoft.com/wdsi/filesubmission)).

## Neden yönetici onayı ister?

Yalnızca kurarken, kaldırırken ve EMYDPI'dan geçerken sorar. Panel normal kullanıcı yetkisiyle çalışır.
Arka plandaki hizmet, DNS kuralını yazabilmek için sistem yetkisiyle (LocalSystem) çalışır. Hizmete yalnızca programı kuran kullanıcı ve yöneticiler komut verebilir, ağdan erişilemez.

## Bilgisayarda neyi değiştirir?

| Ne | Nerede |
|---|---|
| Program | `C:\Program Files\W5LF DPI` |
| Ayarlar ve günlük | `C:\ProgramData\W5LF DPI` |
| Windows hizmeti | `W5lfDpi` |
| Listendeki siteler için DNS kuralı | `HKLM\SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig\{5B0C7B0E-35D1-4B6B-9C0A-57354C460D01}` |
| Programı kuran kullanıcının kaydı | `HKLM\SOFTWARE\W5LF DPI` |
| Oturum açılınca simgeyi başlatan kayıt | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` |
| Başlat menüsü kısayolu | `W5LF DPI` |

**Kaldır** bunların hepsini siler. İki istisna vardır:

- EMYDPI'dan geçtiysen alınan `hosts` ve DNS kuralı yedekleri `C:\ProgramData\W5LF DPI` içinde kalır, EMYDPI da kendiliğinden geri açılmaz.
- Discord güncelleme köprüsü açıksa Discord'un iki ayar dosyasına köprünün adresi yazılır. Köprü kapatılınca veya program kaldırılınca geri alınır.

## Nereye bağlanır?

- **Seçtiğin siteler.** Listende olmayan siteler, oyunlar ve programlar W5LF DPI'dan geçmez.
- **DNS hizmetleri.** Seçtiğin sitelerin adresini şifreli olarak Cloudflare, Google veya AdGuard'a sorar. Hepsi engelliyse son çare olarak Quad9'a şifresiz sorar. Bu hizmetler sorulan site adlarını görür.
- **GitHub.** Günde iki kez yeni sürüme bakar.

Yapımcının sunucusu, kullanım istatistiği, reklam veya hesap sistemi yoktur.

## Ne yapmaz?

- Site trafiğinin şifresini çözmez ve bilgisayara sertifika kurmaz. Parolalarını ve mesajlarını göremez.
- Sürücü kurmaz, başka programlara kod eklemez, tuşları veya ekranı okumaz.
- Başka DPI araçlarını kendiliğinden kapatmaz. EMYDPI'ı yalnızca sen onay verirsen durdurur.
- Bir VPN değildir: IP adresini gizlemez ve seni anonim yapmaz.

Discord güncelleme köprüsü (varsayılan olarak kapalı) farklı çalışır: Discord'un güncelleme dosyalarını onun yerine kendisi indirir ve bilgisayarın içinde Discord'a verir.
Yalnızca Discord'un güncelleme adreslerine izin verir, hesabın ve mesajların buradan geçmez.

## Günlükte ne var?

Bağlandığın seçili sitelerin adları, saatleri ve hatalar. Günlük yalnızca bilgisayarında durur, en fazla 512 KB civarında tutulur ve hiçbir yere gönderilmez. Birine göndermeden önce içindeki site adlarına bak.

## Güncellemeler nasıl korunuyor?

Her sürüm yayıncının gizli anahtarıyla (ECDSA P-256) imzalanır. Bu anahtar GitHub'da bulunmaz, derlenen dosya kaynak kanıtı doğrulandıktan sonra yayıncının bilgisayarında imzalanır. İmza, SHA-256 veya sürüm numarası tutmazsa dosya kurulmaz, eski sürüme de dönülmez. GitHub hesabı ele geçirilse bile gizli anahtar olmadan kurulu programlara sahte güncelleme gönderilemez. Yeni indirenler ise dosyayı yukarıdaki gibi kendileri denetlemelidir.

## Açık bildirme

Bir güvenlik sorunu bulursan [Issues](https://github.com/zenxy177/W5LF-DPI/issues) sayfasından "güvenlik" başlığıyla haber ver. Kötüye kullanılabilecek ayrıntıları herkese açık yazma, yalnızca iletişime geçmek istediğini belirt.
