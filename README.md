# W5LF DPI

Discord, Roblox ve kendi eklediğin siteler için yerel bağlantı aracı (Windows 10/11).
Uzak sunucu kullanmaz, trafiğin şifresini çözmez, sertifika kurmaz.

## Kullanım

1. [W5LF-DPI.exe](https://github.com/zenxy177/W5LF-DPI/releases/latest/download/W5LF-DPI.exe) dosyasını indirip aç, **Kur**'a bas ve yönetici onayını ver.
2. Discord ve Roblox hazır gelir; tarayıcıda da uygulamada da çalışır. Başka site için adresi veya sayfanın bağlantısını yapıştırıp **Ekle**'ye bas ya da **Hazır siteler**den seç.
   Ekledikten sonra tarayıcının bütün pencerelerini kapatıp yeniden aç, yoksa eski engel sayfası görünebilir.
3. Discord güncelleme ekranında takılıyorsa **Discord güncelleme köprüsü**nü aç, Discord'u tamamen kapatıp yeniden başlat.
4. Kaldırmak için paneldeki **Kaldır** düğmesini kullan.

IP adresi engellenen siteler, Discord ses trafiği ve oyunların kendi bağlantıları (UDP) kapsam dışıdır.

## Güvenli mi?

- **Kaynak kodu açık.** Site trafiğinin şifresini çözmez, sertifika veya sürücü kurmaz, kullanım bilgisi toplamaz.
- **Dosyanı denetleyebilirsin.** Panelde **Güvenlik** > **Dosyayı doğrula**, ya da programı hiç açmadan SHA-256 karşılaştırması.
- **Windows uyarabilir.** Ücretli yayıncı sertifikası olmadığı için "bilinmeyen yayıncı" uyarısı çıkabilir. Virüs korumanı kapatma, önce dosyayı doğrula.

Neyi değiştirdiği, nereye bağlandığı ve neyi kaydettiği: [SECURITY.md](SECURITY.md)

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

Yeni sürüm yayınlamak için `src\Version.cs` içindeki numarayı artır, commit'leyip gönder ve `yayinla.ps1` betiğini çalıştır.

## Derleme

Ek kurulum gerekmez, Windows'un içindeki C# derleyicisi kullanılır.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1         # dist\W5LF DPI.exe
powershell -ExecutionPolicy Bypass -File build.ps1 -Test   # testler
dist\tests.exe --canli                                     # yöntemleri kendi hattında dener
```

Tasarım: [docs/superpowers/specs](docs/superpowers/specs/2027-01-01-w5lf-dpi-design.md)
