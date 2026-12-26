# Mag Server Manager masaüstü uygulaması

## Kurulum

Bilgisayarınıza uygun paketi seçin. Kurulum dosyalarını aynı bilgisayarda derlediyseniz `desktop/dist` klasöründe bulabilirsiniz.

| Sistem | Paket | Kurulum |
| --- | --- | --- |
| Apple Silicon Mac | `mac-arm64.dmg` | Açın, Mag Server Manager’ı Uygulamalar klasörüne sürükleyin. |
| Intel Mac | `mac-x64.dmg` | Aynı adımları Intel paketiyle uygulayın. |
| Windows x64 | `win-x64.exe` | Kurulum sihirbazını çalıştırın ve Başlat menüsünden uygulamayı açın. |
| Ubuntu / Debian x64 | `.deb` | Yazılım Merkezi ile açın veya dosya klasöründe `sudo apt install ./Mag-Server-Manager-*.deb` çalıştırın. |
| Fedora x64 | `.rpm` | Yazılım yöneticisi ile açın veya `sudo dnf install ./Mag-Server-Manager-*.rpm` çalıştırın. |
| Diğer Linux x64 masaüstleri | `.AppImage` | Dosyaya çalıştırma izni verin ve açın. |

.NET, Node.js, tarayıcı, SQL Server veya Docker kurmanız gerekmez. Linux’ta eksik sistem kütüphanelerini otomatik kurmak için DEB veya RPM paketini dağıtımın paket yöneticisiyle açın. İnternet bağlantısı ve yönetici onayı gerekebilir. AppImage sistem paketlerini yüklemez. macOS paketi yerel imzalıdır ve Apple noter onayı yoktur. Windows paketi imzasızdır. İşletim sistemi uyarı verebilir.

## İlk açılış

1. İlk hesap tüm yetkilere sahip **SuperAdmin** olur. Yönetici e-postanızı ve parolanızı seçin. Parolada en az 10 karakter, bir büyük harf, bir küçük harf ve bir rakam kullanın.
2. Hesabı oluşturduktan sonra aynı bilgilerle oturum açın.
3. **Kullanıcılar** sayfasında hesabınızın rolünü kontrol edebilirsiniz. Başka bir kullanıcı ekleyecekseniz **Kullanıcı ekle** ile görevine uygun rolü seçin. İlk kurulum ekranı ikinci bir hesap oluşturmaz.
4. **Sunucu ekle** ile yönetmek istediğiniz sunucunun SSH bağlantısını tanımlayın.

Uygulama her bilgisayarda ayrı bir yerel panel oluşturur. Web sürümündeki SQL Server kayıtları otomatik aktarılmaz. Kullanılan bilgisayarda yerel sunucuyu ve arayüzü birlikte başlatır. İlk açılışta kullanıcı klasörüne bir SQLite veritabanı ve rastgele bir anahtar yazar. Dışarıdan gelen webhook ve ajan bildirimleri bu yerel panele ulaşamaz. İzleme, alarmlar ve planlı yedeklemeler yalnızca program açıkken çalışır. Kesintisiz çalışması gereken görevler için web kurulumunu açık tutun. Uzak sunuculardaki Docker, SSH ve ilgili hizmetler kendi kurulum gereksinimlerini korur.

## Aynı pencerede birden çok sekme

Bir bağlantıya sağ tıklayıp **Yeni sekmede aç** seçin. Orta tuş veya macOS’ta Cmd, Windows ve Linux’ta Ctrl tuşuyla tıklamak bağlantıyı arka planda açar. Kılavuzdaki gibi yeni sekme isteyen bağlantılar da aynı pencerede açılır. Dış siteler için onay istenir. Bu sekmelerin başlığında sitenin adresi görünür ve panel oturumu siteye aktarılmaz.

- Sekmeye tıklayarak geçiş yapın. Açık sayfadaki form ve kaydırma konumu korunur.
- **+** veya **Cmd/Ctrl+T** ile yeni bir panel sekmesi açın.
- **Ctrl+Tab** ve **Ctrl+Shift+Tab** ile sekmeler arasında ilerleyin.
- **×**, sekme başlığında orta tuş veya **Cmd/Ctrl+W** ile sekmeyi kapatın. Son sekmeyi kapatmak uygulamayı kapatır.
- Panelden çıkış yaptığınızda diğer sekmeler kapanır.

## Veriler ve yedekler

**Dosya → Veri klasörünü aç** menüsü konumu gösterir. Windows ve Linux’ta menüyü görmek için Alt tuşunu kullanabilirsiniz.

- macOS `~/Library/Application Support/Mag Server Manager/data`
- Windows `%APPDATA%\Mag Server Manager\data`
- Linux `~/.config/Mag Server Manager/data` veya XDG yapılandırma dizinindeki karşılığı

Yedek almadan önce programı kapatın. Tüm `data` klasörünü güvenli bir konuma kopyalayın. `mag.db` veritabanını, `master.key` kayıtlı sırları açan anahtarı, `backups` yerel yedekleri ve `logs` günlükleri içerir. Anahtar dosyasını gizli tutun. Kaybolursa kayıtlı bağlantı parolaları kurtarılamaz. Geri yüklerken program kapalıyken tüm klasörü birlikte geri koyun. Güncellemeden önce yedek alın.

## Kaynak koddan derleme

Derleme bilgisayarında .NET 10 SDK ve depodaki `.nvmrc` ile uyumlu Node.js gerekir. Son kullanıcıya yalnızca kurulum paketini verin.

```sh
cd desktop
npm ci
npm test
npm run test:tabs
npm start
npm run dist
```

`npm test` geçici bir klasörde ilk kurulum, giriş, sayfa erişimi, kapatma ve yeniden başlatmayı dener. `npm run test:tabs` grafik oturumunda sekme davranışlarını doğrular ve önce `npm test` ile oluşturulan sunucuyu kullanır. `npm run dist` çalışan işletim sistemi ve mimarisine göre paketler. Hedefi açıkça seçmek için örneğin `npm run dist -- osx-x64` kullanın. RPM üretimi için Linux ve rpmbuild gerekir. GitHub Actions içindeki **Masaüstü paketleri** iş akışı elle veya `desktop-v*` etiketiyle çalıştırılabilir. Paketleri iş akışının çıktılarında saklar.

Masaüstü şeması ilk kurulumda EF modelinden oluşturulur. Şemayı değiştiren gelecek sürümlerde mevcut dosyalar için ayrıca SQLite yükseltme adımı eklenmelidir. Harici eklentilerin SQL Server migration’ları masaüstünde çalıştırılmaz.
