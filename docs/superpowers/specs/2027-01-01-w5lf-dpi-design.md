# W5LF DPI: tasarım

Durum: onaylandı (2027-01-01)

## Amaç

Discord, Roblox ve kullanıcının kendi eklediği siteleri açan, bize ait bir Windows programı.
İlham kaynağı: [EMYDPI](https://github.com/yigitislamoglu/EMYDPI). Kod sıfırdan yazılır.

**Kullanıcının söyledikleri:** EMYDPI tarzında olsun, Discord ve Roblox gelsin, istediğimiz siteler
eklenebilsin. Şimdilik yalnızca kendisi kullanacak, ileride başkalarına da açacak.

Aşağıdaki diğer kararlar öneridir.

## Kapsam

**İlk sürümde var**
- Windows 10/11, Türkçe panel, aç/kapat düğmesi, saatin yanında simge
- Discord ve Roblox anahtarları
- Site ekleme, silme, Denetle
- Yöntemi otomatik bulma, bağlantı testi, günlük
- Bilgisayarla birlikte açılma (isteğe bağlı)
- Yapılan her değişikliği geri alan kapatma ve kaldırma

**İlk sürümde yok, dağıtıma açarken eklenecek**
- Kurulum paketi, Windows dijital imzası, antivirüs bildirimleri, yardım sayfaları

**Yapılmayacak**
- Android, Linux, macOS
- Trafiğin şifresini çözme, sertifika kurma, veri toplama

**Başarısızlık sayılır:** kapatınca veya çökünce internetin bozuk kalması; listede olmayan sitelerin etkilenmesi.

## Yaklaşımlar

| Yol | Artısı | Eksisi |
|---|---|---|
| **A. Yerel DNS + yerel aracı (seçim)** | Sürücü yok, yalnızca listedeki siteler geçer, alt adresler kendiliğinden kapsanır | Tarayıcıda elle seçilmiş "Güvenli DNS" bunu atlar |
| B. Ağ sürücüsü (WinDivert; GoodbyeDPI, zapret) | En güçlü yöntemler, UDP'yi de kapsar | Sürücü gerekir, antivirüs ve oyun hile korumalarıyla sorun çıkarabilir |
| C. Sistem proxy ayarı | En basit | Proxy ayarına uymayan uygulamalarda çalışmaz |

A seçildi: isteğe bağlı siteler için en uygunu ve ileride dağıtması en kolayı.
EMYDPI'dan farkı: `hosts` dosyasına yüzlerce satır yazmak yerine alan adı başına tek DNS kuralı kullanılır.

**Dil:** C#, Windows'ta hazır bulunan .NET Framework 4 ve derleyicisi. Ek kurulum gerekmez, tek küçük
`.exe` çıkar. Rust'ta arayüz işi uzar; Python'da paket büyür ve antivirüs uyarısı artar.

## Parçalar

Tek `.exe`, iki görev: arka plan hizmeti ve panel.

1. **DNS kuralları:** Her alan adı için (`.ornek.com` ve kendisi) Windows NRPT kuralı, sorguyu yerel DNS'e
   yollar. Kurallar bize ait bir işaret taşır; yalnızca işaretli olanlar silinir.
2. **Yerel DNS:** Listedeki adlara `127.87.x.x` aralığından yerel adres verir. Her ad ayrı adres alır;
   aynı sertifikayı paylaşan alt adresler böylece tarayıcıda karışmaz. AAAA ve HTTPS kayıtları boş döner.
3. **Gerçek adres bulma:** Birden fazla şifreli DNS sunucusu (Cloudflare, Google, Quad9), yedekli.
   Özel veya yerel ağ adresi dönerse reddedilir.
4. **Aracı:** Yerel 443'te ilk TLS paketini okur, site adını bulur, listede yoksa reddeder. Paketi seçili
   yöntemle bölerek gönderir, sonrasını değiştirmeden aktarır. Yerel 80, https'ye yönlendirir.
5. **Yöntemler:** TCP bölme, TLS kaydı bölme, ikisi birlikte, ters sıra (kısa TTL), acil veri (OOB).
   Site başına çalışan yöntem hatırlanır. Sunucudan cevap gelmeden koparsa sıradaki denenir.
   TCP hiç kurulamıyorsa ağ veya IP engeli sayılır, yöntem değiştirilmez.
6. **Hizmet:** Kuralları başlarken ekler, dururken siler. Bilgisayarla her zaman başlar; program kapalı
   ayarlanmışsa yalnızca elektrik kesintisinden kalan kuralları temizler ve bekler. Kural yazabilmek için
   sistem yetkisiyle çalışır.
7. **Panel:** Normal yetkiyle çalışır, hizmetle yalnızca kuran kullanıcıya ve yöneticilere açık yerel bir
   kanaldan konuşur. Yönetici onayı yalnızca kurulum, kaldırma ve EMYDPI geçişinde istenir.

Ayarlar ve günlük `C:\ProgramData\W5LF DPI` altında durur. Günlük boyutu sınırlıdır.

## Site ekleme ve Denetle

Girilen değer temizlenir (`https://www.ornek.com/sayfa` → `ornek.com`). Geçersiz adlar, IP adresleri ve
`com`, `com.tr` gibi genel uzantılar reddedilir. Denetle şu sonuçlardan birini verir:

- Zaten açılıyor, eklemen gerekmez
- DNS veya ad engeli var, W5LF DPI açabiliyor (çalışan yöntemle)
- Adrese ulaşılamıyor: IP engeli veya site kapalı, bu yöntemle açılmaz
- Hiçbir yöntem işe yaramadı

Sertifikası doğrulanmayan bağlantı başarılı sayılmaz.

## EMYDPI'dan geçiş

`hosts` satırları DNS kurallarından önce geldiği için EMYDPI'ın satırları kaldıkça W5LF DPI Discord ve
Roblox'u devralamaz. Panel bunu algılar ve sorar. Onay verilirse: `hosts` yedeklenir, yalnızca yerel adrese
giden Discord ve Roblox satırları kaldırılır, EMYDPI durdurulur ve otomatik başlaması kapatılır.
EMYDPI'ın DNS kuralı (NRPT) da yedeklenip kaldırılır. Dosyaları silinmez. Bu adım onaysız çalışmaz.
Geçiş yapılmadıkça W5LF DPI çakışan servisi devralmaz; eklenen siteler yine çalışır.
W5LF DPI kaldırılınca EMYDPI kendiliğinden geri açılmaz.

## Bilinen sınırlar

- IP adresi engellenen siteler açılmaz.
- Discord sesli sohbeti ve oyun içi bağlantılar (UDP) programdan geçmez.
- Köprü, Discord'un `settings.json` ve `launcher_settings.toml` dosyalarındaki güncelleme adresine uymasına dayanır.

## Discord güncelleme köprüsü

Kullanıcının isteğiyle ilk sürüme alındı. Varsayılan kapalı, panelden açılır.

- Hizmet `127.0.0.1:44387` adresinde dinler, yalnızca `updates.discord.com/distributions/` ve
  `*.dl2.discordapp.net` adreslerine gider. Listedeki paket adreslerini köprüye çevirir.
- Discord sunucusuna TLS 1.3 ile bağlanır. Windows 10'da sistem desteği olmadığı için küçük bir istemci
  Windows CNG üzerinde yazıldı; sertifika zinciri, ad ve imza her zaman doğrulanır.
- Discord'un ayarını panel yazar (dosyalar kullanıcınındır), yalnızca köprü gerçekten çalışırken. Başkasının
  yazdığı adrese dokunmaz. Köprü kapanınca, kaldırılınca veya hizmet uzun süre yoksa geri alır.
- Program kapalıyken de köprü açık kalır, yoksa Discord olmayan bir adrese bakıp açılamaz.
- Bağlantı testi, TLS 1.2'nin kesildiğini görürse köprüyü açmayı önerir.

## Güncelleme

Kaynak GitHub Releases. Her sürümde `W5LF-DPI.exe`, `surum.txt` (sürüm ve SHA-256) ve `surum.imza` bulunur.
Hizmet sistem yetkisiyle çalıştığı için GitHub'a tek başına güvenilmez: `surum.txt` ECDSA P-256 ile imzalıdır,
açık anahtar programın içindedir, gizli anahtar yalnızca yayıncının bilgisayarındadır. Eski sürüme dönülmez.
Kurulumu kullanıcı panelden başlatır; yönetici onayı gerekmez. Yeni hizmet açılamazsa eski dosya geri konur.

## Doğrulama

- Otomatik testler: TLS paketini okuma ve bölme, DNS mesajları, site adı temizleme, kural ekleme ve silme.
- Gerçek testler: Discord, Roblox ve eklenen bir site açılıyor; listede olmayan site etkilenmiyor.
- Kapatma, hizmeti zorla sonlandırma ve kaldırma sonrası geride kural kalmıyor.
