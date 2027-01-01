# W5LF DPI

**Discord, Roblox ve kendi eklediğin siteler için ücretsiz, açık kaynaklı bağlantı aracı.** Windows 10 ve 11'de çalışır.

[![Derleme](https://github.com/zenxy177/W5LF-DPI/actions/workflows/derle.yml/badge.svg?branch=main)](https://github.com/zenxy177/W5LF-DPI/actions/workflows/derle.yml)
[![Son sürüm](https://img.shields.io/github/v/release/zenxy177/W5LF-DPI?label=s%C3%BCr%C3%BCm)](https://github.com/zenxy177/W5LF-DPI/releases/latest)
[![Lisans: MIT](https://img.shields.io/badge/lisans-MIT-blue)](LICENSE)

![W5LF DPI paneli: solda kurt simgesi ve "Çalışıyor" yazısı, sağda Discord ve Roblox anahtarları ile eklenen siteler](docs/gorsel/siteler.png)

- **Yalnızca seçtiklerin geçer.** Listende olmayan sitelere, oyunlara ve programlara dokunmaz.
- **Uzak sunucu yok.** Bağlantı bilgisayarından doğrudan siteye gider, trafiğinin şifresi çözülmez.
- **Kendisi ayarlanır.** 20 yöntem arasından çalışanı bulur ve hatırlar.
- **Tam kaldırılır.** Tek düğmeyle hizmetini ve DNS kuralını siler.

## Kurulum

1. **[W5LF-DPI.exe dosyasını indir](https://github.com/zenxy177/W5LF-DPI/releases/latest/download/W5LF-DPI.exe).** Başka bir yerden indirme.
2. İstersen açmadan önce [dosyayı doğrula](SECURITY.md#dosyanı-doğrula).
3. Dosyayı aç, **Kur**'a bas ve yönetici onayını ver. Discord ve Roblox hazır gelir.

Windows "bilinmeyen yayıncı" uyarısı gösterebilir, çünkü programın ücretli yayıncı sertifikası yok. Virüs korumanı kapatma, önce dosyayı doğrula.

## Kullanım

- **Site ekle:** Adresi veya sayfanın bağlantısını yapıştırıp **Ekle**'ye bas. Sonra tarayıcının bütün pencerelerini kapatıp yeniden aç, yoksa eski engel sayfası görünebilir.
- **Discord güncelleme ekranında takılıyorsa:** **Sorun giderme** sayfasından **Discord güncelleme köprüsü**nü aç, Discord'u tamamen kapatıp yeniden başlat.
- **Bir site açılmıyorsa:** **Sorun giderme** sayfasından bağlantıyı test et.
- **Kaldırmak için:** **Ayarlar** sayfasındaki **Kaldır** düğmesini kullan.

IP adresi engellenen siteler, Discord ses trafiği ve oyunların kendi bağlantıları (UDP) kapsam dışıdır. W5LF DPI bir VPN değildir, IP adresini gizlemez.

## Güvenli mi?

Sözümüze güvenmek zorunda değilsin, kendin denetleyebilirsin:

- **Kaynak kodu açık.** Sertifika veya sürücü kurmaz, kullanım bilgisi toplamaz.
- **Dosyayı GitHub derler.** 1.5.1 ve sonraki sürümler bu depodaki koddan, [herkese açık kayıtla](https://github.com/zenxy177/W5LF-DPI/actions/workflows/derle.yml) derlenir.
- **Her sürüm imzalı.** Panelde **Güvenlik** > **Dosyayı doğrula** ile kopyanın gerçek olduğunu görebilirsin.

![Güvenlik sayfası: dosya doğrulama düğmesi ve programın ne yaptığını, neyi değiştirdiğini ve nereye bağlandığını anlatan bölümler](docs/gorsel/guvenlik.png)

Neyi değiştirdiği, nereye bağlandığı ve neyi kaydettiği: **[SECURITY.md](SECURITY.md)**

## Yöntemler ve otomatik geçiş

Bağlantının ilk mesajı 20 farklı yöntemle bölünebilir. **Otomatik** seçiliyken:

- Yöntem bağlanamazsa diğerleri denenir, çalışan o site için hatırlanır.
- Bağlantı kurulup iki kez yarıda kesilirse o yöntem o adres için 10 dakika atlanır.
- Ağ değişince ve program açılınca kayıtlı yöntemler arka planda yeniden sınanır.

Paneldeki **Yöntem** kutusundan tek bir yöntem de seçebilirsin; o zaman başkasına geçilmez.

## Başka DPI araçları

GoodbyeDPI, zapret, ByeDPI, SpoofDPI, PowerTunnel veya GreenTunnel açıksa panel uyarır. Discord, Roblox ya da gerekli bir port
başka bir programdaysa o programın adını gösterir. W5LF DPI bu programları kendisi kapatmaz. EMYDPI için panelde ayrıca geçiş düğmesi vardır.

## Güncelleme

Program günde iki kez bu deponun son sürümüne bakar. Yeni sürüm varsa panelde **Güncelle** düğmesi çıkar.
Her sürüm yayıncının anahtarıyla imzalıdır; imzası, SHA-256 değeri veya sürüm numarası tutmayan dosya kurulmaz.
Yeni sürüm açılamazsa eskisine dönülür. Bu denetim dışında GitHub'a bir bilgi gönderilmez.

Sürümlerde neyin değiştiği: [DEGISIKLIKLER.md](DEGISIKLIKLER.md)

Yeni sürüm yayınlamak için `src\Version.cs` içindeki numarayı artır, `DEGISIKLIKLER.md` dosyasına bölümünü yaz, commit'leyip gönder ve `yayinla.ps1` betiğini çalıştır.
Betik, GitHub'ın derlediği dosyayı indirir, kaynak kanıtını doğrular ve imzalayıp yayınlar.

## Derleme

Ek kurulum gerekmez, Windows'un içindeki C# derleyicisi kullanılır.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1         # dist\W5LF DPI.exe
powershell -ExecutionPolicy Bypass -File build.ps1 -Test   # testler
dist\tests.exe --canli                                     # yöntemleri kendi hattında dener
```

Tasarım: [docs/superpowers/specs](docs/superpowers/specs/2027-01-01-w5lf-dpi-design.md)

## Lisans ve ad

Kod [MIT lisansıyla](LICENSE) açıktır. "W5LF DPI" adı ve kurt simgesi lisansa dahil değildir: değiştirilmiş sürümler başka bir ad ve simge kullanmalıdır. Ayrıntılar: [MARKA.md](MARKA.md)
