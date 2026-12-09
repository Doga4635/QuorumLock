# QuorumLock

QuorumLock, aynı etkinliğin sınırlı kontenjanına eşzamanlı istekler geldiğinde fazla satış yapmadan rezervasyon tutan bir mini SaaS uygulamasıdır. Bir rezervasyonun nasıl değiştiği denetim kaydından, ilgili bildirimin ulaşıp ulaşmadığı ise webhook teslimat ekranından izlenebilir.

## Docker ile çalıştırma

Docker Engine/Desktop ve Docker Compose v2 gerekir. Compose, SQL Server 2022 Developer imajını `linux/amd64` olarak çalıştırır. Uçtan uca doğrulama için x86-64 bir Docker host kullanın; Apple Silicon üzerinde emülasyon gerekebilir ve Microsoft SQL Server bu yapılandırmayı desteklemez.

İlk kurulumda proje kökünde:

```bash
cp .env.example .env
docker compose up --build -d
```

Bundan sonra tek başlatma komutu `docker compose up --build -d`. [http://localhost:8080](http://localhost:8080) adresini açın. Örnek ayarlarla `admin`, `operator` veya `viewer` kullanıcısıyla, `.env` içindeki `DEMO_DATA_PASSWORD` değerini kullanarak giriş yapabilirsiniz.

- SQL sağlığı, `sqlcmd` ile kimlik doğrulamalı bir `SELECT 1` çalıştırılarak kontrol edilir. API bu kontrol geçmeden başlatılmaz.
- API, `APPLY_MIGRATIONS=true` ile HTTP trafiğini kabul etmeden önce EF Core migration’larını uygular. `DEMO_DATA_ENABLED=true` migration’ı da çalıştırır ve eksik demo kullanıcıları ile havuzları ekler; mevcut kayıtları, parolaları ve satış bitiş tarihlerini sıfırlamaz.
- Nginx, Vite çıktısını sunar ve aynı origin üzerindeki `/api` isteklerini yol, sorgu ve HTTP durum kodu korunarak API’ye iletir. Yalnızca Nginx’in portu host’a açılır.
- `docker compose ps` servis durumlarını, `docker compose logs -f sql api frontend` başlangıç ve çalışma günlüklerini gösterir. SQL ayağa kalktıktan hemen sonra migration devam ediyorsa Nginx kısa süreli `502` dönebilir.
- `docker compose down` servisleri durdurur; SQL verisi adlandırılmış volume’da kalır. `docker compose down -v` ise bu veriyi siler.

| Değişken | İşlev |
| --- | --- |
| `MSSQL_SA_PASSWORD` | Yerel SQL parolası; SQL Server karmaşıklık kurallarına uymalıdır. Compose bağlantı dizesi için çift tırnak içermeyen bir parola seçin. |
| `JWT_SIGNING_KEY` | JWT imzalama anahtarı; en az 32 bayt. Örnek değeri yalnızca yerel demo için kullanın. |
| `APPLY_MIGRATIONS` | API başlangıcında şemayı günceller. Hem bu hem seed kapalıysa şema önceden hazırlanmış olmalıdır. |
| `DEMO_DATA_ENABLED`, `DEMO_DATA_PASSWORD` | Demo seed anahtarı ve yeni demo kullanıcılarına atanacak ortak parola. |
| `FRONTEND_PORT` | Host’ta dinlenen port; varsayılan `8080`. |
| `WEBHOOK_TARGET_URL` | İsteğe bağlı varsayılan webhook alıcısı. Örneğin Docker Desktop’ta host üzerinde çalışan bir test alıcısı için `http://host.docker.internal:9000/webhooks`. |

Çok aşamalı imajların çalışma katmanında .NET SDK veya Node.js bulunmaz. Compose, yerel portfolyo demosu içindir: SQL Server Developer lisansı, `sa` hesabı, demo kullanıcıları ve yerel HTTP ayarları gerçek bir üretim ortamına taşınmamalıdır.

## Mimari ve katman sınırları

```mermaid
flowchart LR
    Browser["Tarayıcı · React / TypeScript / Tailwind"] --> Nginx["Nginx · statik SPA + /api"]
    Nginx --> Api["ASP.NET Core API · JWT / RBAC / DTO"]
    Api --> Application["Application · kullanım senaryoları / portlar"]
    Application --> Domain["Domain · kurallar ve durum geçişleri"]
    Infrastructure["Infrastructure · EF Core / worker’lar"] -. "portları uygular" .-> Application
    Infrastructure --> SQL[("SQL Server")]
    Infrastructure --> Webhook["Webhook alıcısı"]
```

| Katman | Sorumluluk |
| --- | --- |
| [Domain](backend/src/Domain) | Kontenjan sınırları, satış sonu ve izin verilen rezervasyon durum geçişleri. HTTP veya EF Core’a bağımlı değildir. |
| [Application](backend/src/Application) | DTO’lar, doğrulama, kullanım senaryoları ve işlem sınırları. Kota, rezervasyon, audit ve varsa webhook kuyruğu birlikte kaydedilir. |
| [Infrastructure](backend/src/Infrastructure) | EF Core eşlemeleri ve migration’lar, SQL kalıcılığı, demo seed, süre dolumu ve webhook teslimat işçileri. |
| [API](backend/src/Api) | İnce REST controller’ları, JWT, rol politikaları, DTO tabanlı yanıtlar ve `ProblemDetails`. |
| [Frontend](frontend/src) | Tipli API istemcisi, oturum ve rol bazlı arayüz; yetkilendirmenin kaynağı API’dir. |

## Kontenjan, RowVersion ve idempotency

1. İstemci `POST /api/reservations` ile `eventPoolId`, `quantity` ve her yeni mantıksal işlem için bir `Idempotency-Key` gönderir. Uygun kontenjanı olan ve satışı açık havuzdan miktar düşülür, beş dakikalık `Pending` rezervasyon oluşturulur.
2. SQL Server `rowversion` değeri EF Core’un optimistic concurrency kontrolüdür. İki istek aynı havuz sürümünü okursa, ilk güncellemeden sonra diğeri eski sürümle yazamaz. Başarısız işlem kısmi kota, rezervasyon, audit veya webhook kaydı bırakmaz. Yeniden oynatılabilecek bir rezervasyon yoksa eşzamanlı yazma veya yetersiz kota, `409 Conflict` ve `ProblemDetails` ile bildirilir.
3. İlk başarılı oluşturma `201 Created` döner. Benzersiz indeksle korunan anahtar tekrar geldiğinde aynı kullanıcı mevcut rezervasyonu `200 OK` ile alır; ikinci kez kota düşülmez. Eşzamanlı istekte kaybeden taraf anahtarı yeni bir oturumda tekrar sorgular. Başka kullanıcıya ait anahtar `409` döner. Aynı kullanıcının anahtarı geçerli ama farklı bir gövdeyle yeniden göndermesi yeni işlem sayılmaz; yeni niyet için yeni anahtar kullanın.
4. `Pending` süresi içinde onaylanabilir veya iptal edilebilir. Worker süresi dolan `Pending` kayıtları `Expired` yapar. İptal (onaylanmış rezervasyonlar dahil) ve süre dolumu kotayı iade eder; onay bir kez daha kota düşmez.

## RBAC, denetim ve webhook teslimatı

`POST /api/auth/login` 30 dakikalık bir JWT verir. Korumalı çağrılarda `Authorization: Bearer <token>` kullanılır. Kimlik yoksa `401`, rol yetmiyorsa `403` döner.

Giriş ekranındaki **Kayıt ol** seçeneği veya `POST /api/auth/register` ile kullanıcı adı, e-posta ve en az 12 karakterlik bir parola göndererek Operator hesabı oluşturabilirsiniz. Kayıt otomatik oturum açar; aynı kullanıcı adı veya e-posta tekrar kullanılırsa API `409` döner. Birden fazla kullanıcıyla eşzamanlı rezervasyon denemek için ayrı tarayıcı sekmelerinde farklı hesaplarla oturum açın; aktif kullanıcı adı ve rol yan menüde görünür.

| İzin | Viewer | Operator | Admin |
| --- | --- | --- | --- |
| Havuz, rezervasyon ve audit kaydı okuma | ✓ | ✓ | ✓ |
| Rezervasyon oluşturma, onaylama, iptal etme | — | ✓ | ✓ |
| Havuz oluşturma ve güncelleme | — | — | ✓ |
| Webhook kayıtları, hedef ayarı ve başarısız teslimatı yeniden sıraya alma | — | — | ✓ |

**AuditLog:** Kota ve rezervasyon değişiklikleri aktör, rol, işlem, varlık kimliği, zaman ve JSON `BeforeState` / `AfterState` anlık görüntüleriyle kaydedilir. Yeni rezervasyonun önceki durumu yoktur; süre dolumunu yapan worker için kullanıcı ve rol boş kalır. Kota değişikliği ve rezervasyon geçişi ayrı kayıtlar olarak incelenebilir. Idempotent tekrar yeni kayıt oluşturmaz.

**Webhook:** Bir hedef URL yapılandırılmışsa `reservation.created`, `reservation.confirmed`, `reservation.cancelled` ve `reservation.expired` olayları aynı veritabanı işleminde kuyruğa yazılır. Compose’ta `WEBHOOK_TARGET_URL`, API doğrudan çalıştırılıyorsa `Webhooks__TargetUrl` ile varsayılan hedef atanır. Admin’in Webhook ekranından veya `PUT /api/webhooks/settings` üzerinden kaydettiği ayar varsayılanı geçersiz kılar; `{"targetUrl":null}` yeni teslimatları durdurur. Hedef değişiklikleri mevcut teslimatları etkilemez.

Arka plan worker’ı HTTP POST gönderir, durum kodunu veya hatayı kaydeder. Başarılı 2xx yanıtı `Delivered`; başarısız denemeler `Retrying` olur. En fazla üç otomatik deneme yapılır; ilk tekrar için en az 30, ikinci tekrar için en az 60 saniye beklenir. Admin, `GET /api/webhooks` ile teslimatları listeleyebilir ve `Failed` durumundaki bir teslimatı `POST /api/webhooks/{id}/retry` ile yeniden sıraya alabilir (`202 Accepted`). Alıcı, tekrarlı teslimatları `X-Webhook-Delivery-Id` ile ayırt edebilir.

## Doğrulama

### Derleme ve otomatik testler

Backend için .NET 10 SDK, frontend için Node.js 22 kullanın:

```bash
(cd backend && dotnet build && dotnet test)
(cd frontend && npm ci && npm run build)
```

[Domain testleri](backend/tests/Domain.Tests) durum ve kota kurallarını, [Application testleri](backend/tests/Application.Tests) yarış ve geri oynatma yollarını, [API testleri](backend/tests/Api.Tests) HTTP sözleşmesini, [Infrastructure testleri](backend/tests/Infrastructure.Tests) arka plan işlerini doğrular. Simüle edilen yazma çakışmaları gerçek SQL Server `rowversion` yarışının yerine geçmez; aşağıdaki kontrol istekleri Compose üzerinden gerçek veritabanına gönderir.

### SQL Server üzerinde paralel istekler

Admin olarak satış bitişi gelecekte olan, kapasitesi **1** olan iki yeni havuz oluşturun. Kimliklerini arayüzden veya `GET /api/event-pools` yanıtından alın. Aşağıdaki Bash örneği `curl`, `jq` ve `uuidgen` kullanır; önce demo Operator parolasını ve havuz kimliklerini girin:

```bash
BASE_URL=http://localhost:8080
read -rsp 'Operator parolası: ' DEMO_PASSWORD
printf '\n'
TOKEN=$(jq -nc --arg password "$DEMO_PASSWORD" '{username:"operator", $password}' |
  curl -fsS "$BASE_URL/api/auth/login" -H 'Content-Type: application/json' -d @- |
  jq -er '.accessToken')
unset DEMO_PASSWORD

POOL_A='<birinci-havuz-id>'
POOL_B='<ikinci-havuz-id>'
RUN_ID=$(uuidgen)

reserve() {
  curl -sS -w '\nHTTP %{http_code}\n' "$BASE_URL/api/reservations" \
    -H "Authorization: Bearer $TOKEN" \
    -H "Idempotency-Key: $2" \
    -H 'Content-Type: application/json' \
    --data "$(jq -nc --arg eventPoolId "$1" '{ $eventPoolId, quantity:1 }')"
}

# Farklı anahtar, son kontenjan için yarış: bir 201 ve bir 409.
reserve "$POOL_A" "$RUN_ID-a" & pid=$!
reserve "$POOL_A" "$RUN_ID-b"
wait "$pid"

# Aynı anahtar, aynı kullanıcı: bir 201 ve bir 200; rezervasyon ID’leri aynı.
reserve "$POOL_B" "$RUN_ID-shared" & pid=$!
reserve "$POOL_B" "$RUN_ID-shared"
wait "$pid"
```

Beş dakikalık süre dolmadan her iki havuz için `GET /api/event-pools/{id}` ile `remainingQuota: 0` değerini kontrol edin. Her havuz için kazanan tek rezervasyon, bir `reservation.created` ve bir `eventPool.quotaChanged` kaydı görülmeli. Webhook hedefi önceden ayarlandıysa her kazanan için yalnızca bir `reservation.created` teslimat kaydı oluşmalı. Oluşturulan rezervasyonu iptal edin veya süre dolumunu bekleyin; havuzun kotası yeniden 1 olmalı. Testi tekrar çalıştırmak için yeni havuzlar ve yeni anahtarlar kullanın.
