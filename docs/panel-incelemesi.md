# Mag Server Manager incelemesi

İnceleme giriş, ana panel, gezinme, metrikler, terminal komut kayıtları ve servis yönetimi akışlarına odaklandı. Bulgular kod incelemesine ve geçici yerel test ortamına dayanıyor. Canlı sistem ayarları, trafik ve kullanıcı davranışları ölçülmedi. Bu yüzden kullanım sıklığına dayanarak bir modülün kaldırılmasını önermiyorum.

## Öncelikli açık işler

### 1. Terminal kayıtlarında sessiz kayıp • Yüksek

**Deney** — Boş bir `TerminalCommandQueue` üzerinde okuyucuyu başlatmadan 10.001 kez `TryEnqueue` çağırdım. 10.001 çağrı başarı bildirdi. Ardından kuyruğu boşalttığımda 10.000 kayıt çıktı. Kapasite aşıldığında [kuyruk](../src/ServerManager.Application/Terminal/TerminalCommandQueue.cs#L15) yeni kaydı düşürüyor. [TerminalManager](../src/ServerManager.Web/Terminal/TerminalManager.cs#L392) yalnızca dönüş değeri false olduğunda uyarı veriyor. Bu deney canlı ortamda kaç kayıt kaybedildiğini göstermez.

**İkinci kayıp noktası** — [TerminalCommandWriter](../src/ServerManager.Web/BackgroundJobs/TerminalCommandWriter.cs#L55) en fazla 100 kaydı birlikte yazıyor. Hata durumunda günlük yazıp paketi temizliyor. [TerminalService](../src/ServerManager.Application/Services/TerminalService.cs#L151) önce komutları kaydediyor, sonra sayacı ve kural olaylarını ayrı çağrılarla işliyor. Son adımlar hata verirse kayıtların bir bölümü kalıcı olmuş olabilir. Paketi doğrudan yeniden göndermek mükerrer kayıt oluşturabilir.

**Öneri** — İlk adımda dolu kuyruk reddini görünür kılın, atılan kayıt sayısını ölçün ve kapasite testini kalıcı hale getirin. Kayıpsız saklama gerekiyorsa kalıcı kuyruk, benzersiz olay kimliği ve aynı kaydı ikinci kez yazmayan bir işleyici kullanın. Komut içeriğini hata mesajına eklemeyin. Kabul testleri kapasite aşımı, veritabanı kesintisi, kısmi yazma ve yeniden başlatmayı kapsamalı.

### 2. Grafiklerde ölçümsüz süreler kaybolabiliyor • Orta

[Seri sorgusu](../src/ServerManager.Infrastructure/Repositories/ServerMetricRepository.cs#L187) yalnızca ölçüm gelen zaman dilimlerini döndürüyor. [Grafik modeli](../src/ServerManager.Web/Models/MetricSeriesModel.cs) bunları etiket listesine dönüştürüyor. İki ölçüm arasında veri toplanmamışsa çizgi kesintisiz devam edebilir. Özellikle kesinti araştırırken yükün arada nasıl değiştiği bilinmiyor.

**Öneri** — Sorgu aralığındaki eksik zaman dilimlerini boş değerle temsil edin, grafikte çizgiyi kesin. Özet değerleri hesaplarken eksik veriyi sıfır saymayın. Bir saatin ortasında 20 dakikası eksik bir test serisiyle kontrol edin.

### 3. Sekme gezinmesinde gereksiz istek ve eski içerik • Orta

[soft-nav.js](../src/ServerManager.Web/wwwroot/js/features/navigation/soft-nav.js#L25) fare sekme bağlantısının üzerinde durunca sayfayı önceden getiriyor. Fare bağlantıdan ayrılınca bekleyen zamanlayıcı iptal edilmiyor. 15 saniyelik süre, yanıtın yeniden kullanılıp kullanılmayacağını belirliyor. Süresi geçen ve açılmayan farklı adreslerin içerikleri bellekten topluca temizlenmiyor. Aynı dosyada geçmiş takibi yalnızca yol adını karşılaştırıyor. Yalnızca sorgu parametresi değişen geçişlerde adres ve içerik ayrışabilir.

**Öneri** — Ön yüklemeyi kaldırıp gerçek tıklama gecikmesini ölçün veya bekleyen çağrıyı fare ayrılınca durdurun. Önbelleğe bir üst sınır koyun, yazma işlemlerinde ilgili içeriği geçersiz kılın. Geri ve ileri gezinme testinde sorgu parametrelerini de kontrol edin.

### 4. Servis yönetiminde değişiklik maliyeti • Orta

[ManagedServiceService.cs](../src/ServerManager.Application/Services/ManagedServiceService.cs) 1.256 satır. Bağlantı bilgisi, günlükler, kurulum, güncelleme, kaldırma ve kurulum sonrası işlemler tek sınıfta. Bu yapı tek başına bir çalışma hatası göstermiyor. İlk ayrıştırma adayı salt okunur bağlantı ve durum sorguları. Sonraki adımda kurulum sonrası işlemler ayrı bir servise taşınabilir. Mevcut uçtan uca kurulum, yedekleme ve kaldırma testlerini koruyun.

## Kaldırma ve sadeleştirme adayları

| Aday | Gözlem ve karar |
| --- | --- |
| Eski `wwwroot/images/mag-mark.png` | Yaklaşık 63 KiB. Yeni ekranlar ve sekme simgesi SVG kullanıyor. Depo içinde eski dosyaya referans bulmadım. Dışarıdan doğrudan bağlanan yer yoksa kaldırılabilir. |
| [Yan menüdeki](../src/ServerManager.Web/Styles/layout/_sidebar.scss#L67) `.nav-soon` ve `.nav-link.is-disabled` | Mevcut menü ve paketli eklentilerde kullanım bulmadım. Özel eklentiler kontrol edildikten sonra bu iki menü stili kaldırılabilir. Sayfalama ve sekmelerdeki diğer `.is-disabled` kuralları kullanılıyor. |
| İki ayrı “Sunucu ekle” düğmesi | Boş listede hem üstte hem ortada aynı bağlantı bulunuyor. [Sunucular](../src/ServerManager.Web/Views/Servers/_ServerList.cshtml) ve [ana panelde](../src/ServerManager.Web/Views/Dashboard/Index.cshtml) birer tane bırakılabilir. |
| Her sayfada jQuery ve Toastr | [Ortak betikler](../src/ServerManager.Web/Views/Shared/_VendorScripts.cshtml) sıkıştırma öncesi toplam 92.784 baytlık iki dosyayı çağırıyor. Uygulama ve paketli eklentilerde doğrudan jQuery kullanımı bulmadım. Toastr buna bağlı. Önce [bildirim katmanını](../src/ServerManager.Web/wwwroot/js/core/notify.js) değiştirip hata, başarı ve alarm bildirimlerini test edin. Tek başına jQuery silinmemeli. |
| Girişte tüm panel modüllerinin eşlemesi | Yerel giriş yanıtının 37.049 baytından 30.630 baytı modül eşleme metniydi. Ölçüm HTTP sıkıştırmasından önce yapıldı. [ScriptImportMap](../src/ServerManager.Web/Services/ScriptImportMap.cs) her üretimde klasörleri tarıyor. Giriş ekranına daha küçük bir eşleme üretilebilir. Önbellek kullanılacaksa eklenti, dosya sürümü ve uygulamanın alt yolu değiştiğinde yenilenmeli. |

## Bu çalışmada giderilenler

- Ana panelin yalnızca bağlantıları yetkiye göre gizlemesi yetersizdi. Sunucu adları ve adresleri için `server.view`, son sistem olayları için `audit.view` kontrolü artık hem sorguda hem görünümde var. `dashboard.view` toplu sayılar ve ortalama metrikler için yeterli kalıyor. [Dört izin kombinasyonu](../tests/ServerManager.Web.Tests/PermissionTests.cs#L10) test edildi.
- Canlı özet artık son sunucuları ve olayları sorgulamıyor. Ekranın kullanmadığı son sunucu kaynakları sorgusu da kaldırıldı. Depo dışı eklentiler doğrudan `IDashboardService.GetSummaryAsync` veya `DashboardSummaryDto.RecentServerResources` kullanıyorsa yeni imzaya ve modele uyarlanmalı.
- Durum dağılımı ve sayaçlar aynı güncellemeden besleniyor. Sürekli olay geldiğinde özet yenilemesinin sonsuza kadar ertelenmesi önlendi. Otomatik grafik ve özet istekleri uygulamanın arka plan yoklaması başlığını taşıyor.
- Hızlı aralık değişikliklerinde eski yanıtın son seçimi ezmesi engellendi. Sunucu metrikleri ve kaynak geçmişi aynı grafik görünümünü kullanıyor. Hareket azaltma tercihi destekleniyor.

## Doğrulama

- 2.646 test geçti. Başarısız veya atlanan test yok. SQL Server ve SSH üzerinden Docker senaryoları geçici yerel konteynerlerde çalıştı.
- Chromium üzerinde giriş, parola görünürlüğü, menü araması, tema değişimi, sunucu listesi, ekleme formu, ana panel ve metrikler kontrol edildi. Ana panel 320–1440 piksel aralığındaki farklı genişliklerde denendi. Gerçek telefon ve Safari kontrolü yapılmadı.
- Görsellerdeki 12 sunucu test verisidir. Ana panel ve sunucu metrikleri geçici SQL verisini kullandı. Ağ yanıt sırası, hata ve geçmişteki işlem seçimi kontrollerinde ayrıca tarayıcıda örnek yanıtlar kullanıldı.
