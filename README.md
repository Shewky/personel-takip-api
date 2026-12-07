# Personel API

Windows hizmet adı **PersonelApi**. Telefon ve tablet bağlantısı için varsayılan adres **https://192.168.1.254:8443**. SQL ve API aynı PC’de çalışabilir. HTA, USB okuyucu kullanımı sırasında açık tutulur.

## Derleme

Bu klasör yapısını GitHub deposuna ekleyin. **Actions → Personel API Windows → Run workflow** üzerinden çalıştırın. İş akışı Windows x64 için bağımsız derleme yapar ve çıktıyı **PersonelApi-win-x64** adıyla verir. Yerel derleme için .NET 10 SDK gerekir.

    dotnet publish PersonelApi/PersonelApi.csproj -c Release -r win-x64 --self-contained true -o publish

## Windows hizmeti ve ilk kurulum sözleşmesi

Derlenen PersonelApi.exe, Windows hizmeti ve konsol uygulaması olarak çalışabilir. Bir sonraki HTA adımında hizmet kaydı, otomatik başlatma, güvenlik duvarı, sertifika kurulumu ve sağlık kontrolü bağlanacaktır. Hizmetin program argümanları şunlardır.

- **--config** Mevcut HTA config.ini dosyasının tam yolu. Verilmezse uygulamanın yanındaki dosya kullanılır. Yol boşluk içeriyorsa komut satırında tırnak içine alın.
- **--certificate-thumbprint** Yerel Bilgisayar / Kişisel sertifika deposundaki HTTPS sunucu sertifikasının parmak izi. Hizmet hesabının özel anahtarı okuyabilmesi ve Android’in sertifika zincirine güvenebilmesi gerekir. IP ile bağlantı için sertifika 192.168.1.254 IP adresini SAN alanında içermelidir.
- **--port** HTTPS portu. Varsayılan 8443. Sertifika verilmediğinde yalnızca yerel deneme için 127.0.0.1:5088 dinlenir.

HTA’nın SQL ayarları [SQL] bölümünden okunur. Windows doğrulamasında SQL yetkisi hizmet hesabına verilir. SQL doğrulamasında mevcut SqlPasswordDpapi değeri, ayarı kaydeden Windows hesabıyla çalışır. Hizmet farklı bir hesapla başlatılacaksa sonraki HTA adımı, hizmete özel ve erişim izinleri kısıtlı ayar dosyasında Windows makine kapsamıyla şifrelenmiş SqlPasswordDpapiMachine değerini üretebilir. Gerçek ayar dosyası, parolalar ve sertifika anahtarları kaynak depoya eklenmemelidir.

## API yolları

Oturum gereken isteklerde Authorization başlığı **Bearer &lt;token&gt;** biçimindedir. Tablet okutmasında aynı başlıkta cihaz anahtarı kullanılır. İlk girişte geçici parola değiştirildikten sonra kullanıcı tekrar giriş yapar. Hizmet yeniden başladığında mevcut oturumlar sona erer.

| Yöntem ve yol | Kullanım | JSON giriş alanları veya sorgu |
|---|---|---|
| GET /health | SQL bağlantısı ve şema kontrolü | — |
| POST /v1/login | Kullanıcı girişi | username, password |
| POST /v1/password | Kendi parolasını değiştirme | currentPassword, newPassword |
| POST /v1/logout | Oturumu kapatma | — |
| POST /v1/qr | Personel QR üretimi | operation |
| POST /v1/scan | Tablet anahtarıyla giriş, çıkış ve mola okutma | qr |
| GET /v1/report | Kendi raporu veya adminin seçtiği personel | date (YYYY-MM-DD), admin için employeeId |
| GET /v1/admin/employees | Personel listesi | — |
| POST /v1/admin/employees | Personel ve kullanıcı oluşturma | employeeNumber, fullName, hireDate (YYYY-MM-DD), username, temporaryPassword |
| POST /v1/admin/devices | Tablet kaydı ve bir kez gösterilen anahtar | name |
| DELETE /v1/admin/devices/{id} | Tablet yetkisini kaldırma | — |
| POST /v1/admin/leave | Onay bekleyen izin kaydı | employeeId, type (YILLIK veya GUNLUK), startDate, endDate, days, deductAnnual, note |
| POST /v1/admin/leave/{id}/approve | İzni onaylama | — |
| POST /v1/admin/leave/{id}/cancel | İzni iptal etme | — |
| POST /v1/admin/annual-leave | Yıllık izin bakiyesi hareketi | employeeId, type (HAK, DEVIR veya DUZELTME), days, note |

QR işlemleri GIRIS, CIKIS, MOLA_BASLAT ve MOLA_BITIR. 60 saniye geçerli PT1 kodu, HTA veya tablette bir kez okutulabilir. Rapor haftası pazartesi başlar. Süreler saniye olarak döner, bitmemiş mesailer açık gösterilir ve tamamlanan net süreye dahil edilmez. İzin bakiyesini mevcut SQL tetikleyicisi değiştirir.

İlk kurulum için HTA’da oluşturulmuş personel şeması gerekir. Bu kaynak paketinde Windows hizmetini makineye kaydetme, Android ekranları ve HTA güncelleme akışı yer almaz.

## Web paneli ve Android 0.1.3

GitHub Actions üzerinden Android APK ve yeni Personel API paketini derleyin. Mesai durumuna göre değişen Android ana ekranı için önce API paketini güncelleyin.

1. Derlenen PersonelApi-win-x64 paketini açın ve aynı adlı klasörü Personel_Kurulum.hta dosyasının yanına koyun.
2. Güncel HTA içinde Ayarlar → API ve Web Panelini Güncelle düğmesini kullanın. Bu adım PersonelApi hizmetini kısa süreyle yeniden başlatır.
3. Ayarlar → Cihaz Bağla bölümündeki HTTPS web paneli adresini iPhone veya iPad üzerinde Safari ile açın. Cihaz ana bilgisayar ile aynı işletme ağında olmalıdır.

Safari, API adresiyle eşleşen ve cihazın güvendiği bir HTTPS sertifikası ister. Kurulu özel sertifikanız iOS üzerinde uygun bir güven profiliyle yüklenmiş olmalı ve tam güven açık olmalıdır. Kurumun geçerli HTTPS sertifikası ve sunucu adı varsa bu adres de kullanılabilir. Kamera okutması sırasında Safari kamera izni ister. Windows üzerindeki ana bilgisayarın genel sertifika dosyası C:\Program Files\PersonelTakip\PersonelApi.cer konumundadır. Özel anahtarı personele dağıtmayın.

Panelde personel girişi, parola değiştirme, mesai/mola QR işlemleri, kamera veya barkod okuyucuyla QR okutma, çalışma ve izin kayıtları ile yönetim ekranları bulunur. Kamera okutucusu için yönetimden alınan cihaz eşleştirme anahtarı gerekir.
