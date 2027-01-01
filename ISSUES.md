# JustGitNet — Kod İncelemesi ve Güvenlik Değerlendirmesi

- **Tarih:** 26 Aralık 2026
- **İncelenen sürüm:** `588c489` + çalışma ağacındaki commit edilmemiş değişiklikler
  (AgentGuide özelliği: `Mcp/AgentGuide.cs`, `McpEndpoint.cs`, `McpTools.cs`, `Account.cshtml*`,
  `site.css`, testler, `README.md`, `smoke.sh` vb.)
- **Kapsam:** `src/JustGitNet` altındaki tüm C#, Razor (`.cshtml`), JS, CSS, proje/konfigürasyon
  dosyaları, `Containerfile`, CI iş akışı ve testlerin yapısı. Üretilmiş EF migration dosyaları,
  ekran görüntüleri ve `docs/` satır satır incelenmedi.
- **Yöntem:** Kaynak kodu okuma; beş paralel derin inceleme (git/push hattı, PR/yetki servisleri,
  sayfalar/XSS, dış servisler/SSRF/oturum/yedekleme, MCP/API/veri modeli) ve kritik bulguların
  elde doğrulanması. **Dinamik sömürü testi çalıştırılmadı; test paketi bu incelemede koşulmadı.**
- **Not:** Çalışma ağacı inceleme sırasında başka bir süreç tarafından düzenlenmeye devam etti
  (`git status` değişkenlik gösterdi). Satır numaraları inceleme anındaki çalışma ağacına (düzeltme
  öncesi duruma) göredir.

---

## Düzeltme Doğrulaması (27 Aralık 2026)

> **Not (30 Aralık 2026):** Bu bölüm `cddd803` commit'indeki durumu anlatır ve sonrasında
> güncellenmedi. `ff7bd0d` ve `c582f10` ile düzeltilenler aşağıdaki tabloda hâlâ "Açık" ya da
> "Kısmen" görünür. Güncel durum, her bulgunun kendi başlığının altındaki **Durum** satırındadır.
> Kod kalitesi listesinde işareti olmayan maddeler düzeltilmedi; etkileri küçük.

İncelenen düzeltme commit'leri (üzerine ayrıca `61edbb7` AgentGuide ve `387d1b9` çift yönlü sync
commit'leri gelmişti):

| Commit | İçerik |
|---|---|
| `57bb61e` | K1 + Y1: `PushCommands` ref adı ve capability doğrulaması |
| `2ad5aa8` | Onay/limit/import/Markdown/token adı düzeltmeleri |
| `cddd803` | Git sürümü, merge yarışları, limitler, yedek, webhook şifreleme, MCP çıktısı, başlıklar, container testi yönü |

**Çalıştırma:** `dotnet test` → **1077 / 1077 test geçti** (7 dk 26 sn, git 2.52.0).
Commit'lerin kendisi doğrulandı; aşağıdaki notlar bu üç commit'in son hâline göredir.

> Çalışma ağacında şu an bu üç commit'e ait olmayan commit edilmemiş test değişiklikleri var
> (`ClientIpTests`, `SecretPushTests`, `BranchRuleGitTests`, `AgentCommentTests`, `ImportTests`,
> `PullDemandTests`). Bunlar O3/O10/O11/O13 için sonraki turu bekleyen testlerdir; mevcut kaynakla
> çalıştırıldıklarında karşılık gelen kaynak değişikliği henüz olmadığı için başarısız olurlar.

### Durum tablosu

| Bulgu | Durum | Açıklama |
|---|---|---|
| **K1** | **Kapandı** | `PushCommands.IsRefName` artık yalnızca `refs/` ile başlayan, git'in kabul ettiği adları geçiriyor (`!`, `^`, boşluk, `..`, `@{`, `.lock`, kontrol karakteri vb. reddediliyor); hatalı istek 400. `receive.hideRefs` değerleri artık `!`/`^` ile başlayamaz. Testler: `PushCommandsTests`, `BranchRuleGitTests`. |
| **Y1** | **Kapandı** | İlk NUL sonrası ikinci NUL/kontrol karakteri içeren capability paketi reddediliyor; yetenekler boşlukla bölünüp `atomic=x` gibi `=değer` ekleri git gibi ayrıştırılıyor. Testler eklendi. |
| O1 | Kapandı | `McpTools.OpenPullRequestAsync` Agent token için `source`un `agent/` ile başlamasını istiyor; testler eklendi. |
| O2 | Kapandı | `Startup.FindFault` git sürümünü ayrıştırıp 2.40 altını reddediyor; `StartupTests` var. Küçük not: sürüm deseni çıkmazsa sessizce geçiyor (fail-open). |
| O3 | **Açık** | `ClientIp`/`TrustedProxyNetworks` varsayılanları değişmedi. (Çalışma ağacındaki yeni `ClientIpTests` bunu bekliyor.) |
| O4 | Kapandı (büyük ölçüde) | Kullanıcı geneli 100 / adres geneli 50 hata sınırı, `MaxCounters` tahliyesi, başarılı girişte "ev IP" muafiyeti. Not: 20k sayaç dolarken en az hatalı sayaçların tahliyesi yoğun flood'da hedef sayacı düşürebilir; dağıtık 100/15 dk sınırı sürüyor. |
| O5 | Kısmen | Adım bütçesi (`BaseSteps=500k + 10×uzunluk`) eklendi, `AddressPattern` atomik gruplara çevrildi. Bütçe **her yorum için ayrı** başladığından 1000×20k yorumluk PR hâlâ sayfa başına ~700M adım üretebilir; sayfa/istek geneli ortak bütçe veya HTML önbelleği önerilir. |
| O6 | Kısmen | `FindAsync` artık `AsSplitQuery()` kullanıyor (kartezyen join kapandı). Mention INSERT'leri transaction'a alındı ama hâlâ kullanıcı başına ayrı SQL ve mention/PullCall sayısı sınırsız. |
| O7 | Kısmen | `JobQueue` tür başına ayrı oda kullanıyor (`import:`, `mirror:`, `push:`, `webhook:`, `maintenance`), `RemoteGit` 3 saat toplam süreli, kullanıcı başına en fazla 2 import. Aynı tür içindeki 4 yuva farklı kullanıcılar arasında hâlâ paylaşılıyor (ör. 4 yavaş mirror diğer mirror'ları bekletir); webhook/push etkilenmez. |
| O8 | Kapandı (dar pencere kaldı) | `MergeAsync` target'ı taşımadan önce kaynak ucun değişmediğini ve PR'ın açık olduğunu yeniden kontrol ediyor; `EndAsync` merge sırasında kapanmış PR'ı `Closed → Merged` uzlaştırıyor. Kontrol ile `ChangeAsync` arasında küçük yarış penceresi ve `merger.MergeAsync`'in kontrollerden önce commit objesi üretmesi (reddedilirse erişilemez obje) kaldı. |
| O9 | Açık | Kontrollerin her yazma token'ıyla raporlanabilmesi/ezilebilmesi değişmedi (README'de belgeli tasarım sınırı). |
| O10 | **Açık** | Secret tarama hâlâ `git log -p` metnine bakıyor; binary/UTF-16/>10 MB atlanıyor. Çalışma ağacındaki yeni `SecretPushTests` bunu bekliyor. |
| O11 | Kısmen | Sayfa üzerinden yapılan commit'lerde (`EditService`, `FixAsync`, `SolveAsync`) `IsCut` artık reddediliyor. **Git push'unda `SecretGate.Answer` hâlâ `IsCut && Findings.Count==0` durumunda kabul ediyor**; `SecretPushTests` bunun için değiştirildi (henüz kod yok). |
| O12 | Açık | Hook çalışmazsa yalnızca log; push kabul edilmeye devam ediyor. |
| O13 | **Açık** | Windows'ta `refs/heads/MAIN` silme koruması değişmedi; `PushPolicy` hâlâ harf büyüklüğüne duyarsız eşleştiriyor. Çalışma ağacındaki yeni test bunu bekliyor. |
| O14 | Kısmen | Kullanıcı başına `GitLimiter` (8 eşzamanlı + 40 kuyruk), gövde için toplam 6 saat sınırı (`LimitedStream`), başarısız token logları için dakikada 30 sınırı (`TokenFailureLog`). Token DB sorgusu hâlâ limiter'dan önce; global süreç sınırı yok (kullanıcı × 8). |
| O15 | Açık | Veri klasörü/DB/anahtar izinleri (0700/0600) değişmedi; `restore-*` artık temizleniyor (bkz. D12). |
| O16 | Açık | Canlı SQLite WAL'e alınmadı. |
| D1 | Açık | Cookie `SameAsRequest`, HSTS/HTTPS yönlendirmesi yok. |
| D2 | Kapandı | Güvenlik başlıkları `Response.OnStarting` + `TryAdd` ile hata sayfalarında da var; `SecurityHeadersTests` eklendi. |
| D3 | Açık | `PublicUrl` yokken `Host`'tan türetme ve `AllowedHosts: "*"` sürüyor. |
| D4 | Kapandı | Şifre değiştirme mevcut şifre denemelerini `LoginThrottle` ile (IP'siz) sınırlıyor; `AccountServiceTests` güncellendi. |
| D5 | Kapandı | Token adı `PlainText.IsHidden` (kontrol karakterleri, U+2028/2029, bidi) reddediliyor. |
| D6 | Kapandı | `JudgeAsync`'te `u.IsActive` eklendi; `PullDemandTests` var. Liste özetleri (`SummariseAsync`) hâlâ `IsActive`/yazar filtresi uygulamıyor. |
| D7 | Kapandı | `CoAuthors.Quote` açıklamadaki `*-by:` satırlarını `>` ile alıntılıyor; `AddTo` son paragraf/trailer mantığı düzeltildi; `CoAuthorTests` güncellendi. |
| D8 | Açık | `OnPostAskAsync(string[] reviewer)` ve `AskAsync` içindeki `usernames.Count` hâlâ null'da patlıyor (kod doğrulandı). |
| D9 | Açık | `AccessLevel` enum sayısal binding'i değişmedi. |
| D10 | Açık | GET yan etkileri (`LookAsync`, `TakeNewAsync`) değişmedi. |
| D11 | Açık | `SecretBox.Open` hâlâ yalnızca `CryptographicException` yakalıyor. |
| D12 | Kapandı (büyük ölçüde) | `PutInPlace` ile all-or-nothing, bozuk DB ayrıştırma hataları `Broken`'a çevriliyor, entry başına boş alan kontrolü, manifest 64 MB sınırı, `restore-*` artık temizleniyor; `BackupTests` eklendi. Mutlak toplam boyut sınırı yerine boş disk kontrolü var. |
| D13 | Açık | Yedek imza/HMAC yok (bilinçli tehdit modeli). |
| D14 | Kapandı | Webhook URL'si `ProtectedUrl` ile şifreleniyor (yeni migration `CloseWebhookAddresses`), eski kayıtlar `OutsideStart`'ta şifreleniyor, README güncellendi. |
| D15 | Açık | `JobQueue.Add` dönüşü hâlâ yok sayılıyor, import başlatma yarışı ve yalnızca `objects` boyut kontrolü sürüyor. |
| D16 | Kapandı | `GitReader.MaxSkip = 100_000`; ötesi boş sayfa. |
| D17 | Kapandı (kısmen) | Metin dışı argümanlar 4096 ile sınırlı (serbest metinler hariç); reviewer sayısı sınırı yok. |
| D18 | Kısmen | `StatusLimiter` ve `McpLimiter` ayrıldı, başarısız token logları sınırlandı; token DB lookup'ı hâlâ limiter öncesi. |
| D19 | Açık | Mention insert'leri transaction'a alındı; olay sayacı yarışı ve SQLite deferred transaction yorumları sürüyor. |
| D20 | Açık | Değişmedi. |
| D21 | Kapandı | `TemporaryObjects` ile commit/tree önce geçici object dizinine yazılıyor, tarama sonrası `Keep` ile repoya alınıyor; `IsCut` reddediliyor; `EditTests` eklendi. |
| D22 | Açık | Değişmedi. |
| D23 | Kısmen | Çakışma içinde ikinci `<<<<<<<` başlangıcı artık reddediliyor; sahte `>>>>>>>`/`=======` ile erken kapanma hâlâ mümkün olabilir (hedef/kaynak SHA'ları PR sayfasında görünür). |
| D24 | Açık | Değişmedi. |
| D25 | Kısmen | `SummariseAsync` onayları yalnızca güncel uç commit'i için sayıyor; yazar/pusher filtresi ve `WaitingService` tarafı sürüyor. |
| D26 | Açık | Değişmedi. |
| D27 | Kapandı | `CommitDiff.Unquote` C kaçışlarını ve sekizli UTF-8 baytlarını çözüyor; `CommitDiffTests` eklendi. |
| D28 | Kapandı | `Answer.AddWords` insan metnini 4 boşlukla girintiliyor; `Add` satır sonu/kontrol karakterlerini değiştiriyor; talimat metni güncellendi. |
| D29 | Kısmen | Boş alan kontrolü ve 64 MB manifest sınırı var; sabit toplam üst sınır yok. |
| B1 | Kapandı | Hatalı `.Where(line => entry.Text.Length > 0)` kaldırıldı (`AddWords`). |
| B2 | Açık | `McpTools.cs:517` `FindCommitAsync(...)!` hâlâ null-forgiving. |
| B3–B15 | Açık | Çoğu değişmedi (B16 testler belirgin şekilde iyileşti; B18 commit'lendi). |

### Düzeltme commit'lerinden kalan yeni/ek notlar

- `57bb61e` sonrası sunucu reddi hâlâ `receive.hideRefs` üzerinden uygulanıyor; geçersiz adlar
  engellendiği için güvenlik açığı kapandı, ancak reddedilen bir ref'in altındaki izinli ref aynı
  push'ta gelirse git yine "hidden ref" diye reddedebilir (yanlış ret; düşük etki). Reddedilen
  komutları git'e hiç göndermemek kalıcı çözüm olur.
- `cddd803` içindeki `GitLimiter` kullanıcı başına bölümlenmiş; toplam git süreci sayısı aktif
  kullanıcı sayısıyla çarpılır ve tek kullanıcı 8 süreci 6 saate kadar tutabilir (O14'ün kalanı).
- `PullService.MergeAsync` nihai kontrollerden önce merge commit objesini repoya yazar; reddedilen
  merge erişilemez obje bırakır (gc'ye kadar, düşük etki).
- Çalışma ağacındaki commit edilmemiş test değişiklikleri O3, O10, O11, O13 ve ilgili davranışlar
  için bir sonraki düzeltme turunu bekliyor; bu üç commit'in kapsamı dışında.

---

## Özet

| Önem | Adet | Başlıklar |
|---|---:|---|
| **Kritik** | 1 | Push politikası bypass'ı (branch kuralları / agent token sınırı) |
| **Yüksek** | 1 | Push komut başlığında NUL / capability ayrıştırma farkı |
| **Orta** | 16 | Agent PR sınırı, git sürümü, proxy güveni, login throttle, Markdown/PR DoS, kuyruk açlığı, merge yarışları, kontrol sahteciliği, secret tarama açıkları, Windows case bypass, git HTTP DoS, dosya izinleri, WAL |
| **Düşük** | 29 | Oturum çerezi/HSTS, Host header, throttle boşlukları, token adı, onay/yarış durumları, yedekleme, MCP girdi sınırları vb. |
| **Bilgi / Kod kalitesi** | 17 | Küçük hatalar, yinelenen kod, test boşlukları, tedarik zinciri sertleştirmesi |

> **Öncelik sırası:** `K1` ve `Y1` birlikte ele alınmalı (aynı push hattı). Ardından `O1–O4`,
> `O9–O13`, `O7–O8`, kalan orta ve düşük maddeler gelir. Ayrıntılı plan raporun sonunda.

---

## Kritik

### K1 — Push politikası bypass'ı: `receive.hideRefs` negasyonu + ham komut listesinin git'e iletilmesi
> **Durum: DÜZELTİLDİ** — `57bb61e`: git'in farklı okuyacağı ref listesi reddediliyor.


**Dosyalar:**
- `src/JustGitNet/Git/PushPolicy.cs:23-88` (özellikle `:35-39` agent kuralı, `:41-44` branch dışı ref'lerin serbest bırakılması, `:80-85` atomic genişletmesi)
- `src/JustGitNet/Git/GitHttpEndpoints.cs:144-148` (`receive.hideRefs={denied.RefName}` üretimi), `:165-179` (`push.Raw`'ın tamamının git'e gönderilmesi), `:170-186` (gate/pending/settle)
- `src/JustGitNet/Git/PushCommands.cs:102-117` (ref adı doğrulaması yalnızca uzunluk + kontrol karakteri)

**Sorun:**
Reddedilen komutlar git'e giden pkt-line listesinden **çıkarılmıyor**; sunucu reddi git'in
`receive.hideRefs` kontrolüne devrediyor:

1. `PushCommands.ParseCommand` yalnızca uzunluk ve kontrol karakterine bakıyor; `!refs/heads/main`
   gibi git için geçersiz/özel anlamlı ref adları kabul ediliyor.
2. `PushPolicy` hedefi reddediyor ve `GitHttpEndpoints` her reddedilen ref için
   `-c receive.hideRefs=<ref>` üretiyor.
3. Git'in `ref_is_hidden()` fonksiyonu baştaki `!` işaretini **negasyon** olarak yorumlar
   (son eşleşen kural kazanır). İstemci ikinci komut olarak `!refs/heads/main` gönderirse
   `receive.hideRefs=refs/heads/main` kuralı `receive.hideRefs=!refs/heads/main` ile etkisizleştirilir.
4. `push.Raw` git'e olduğu gibi gittiği için `!refs/heads/main` komutu git tarafından
   ("funny refname") reddedilse bile, atomik olmayan push'ta `refs/heads/main` güncellenir.
5. Sunucu tarafında `allowed` listesi bu komutları içermediğinden `news` boştur: secret gate
   açılmaz, `pending.Commands` boş kalır, `SettleAsync` çağrılmaz. Push **kaydedilmez**; geri
   alma ref'i tutulmaz, `LastPushAt`/PR/webhook/günlük güncellenmez.

**Etki / Senaryo:**
- **Agent token (tek istek):** `TokenRights.Agent` token'ı normalde yalnızca `refs/heads/agent/*`
  branch'lerine push yapabilir (`PushPolicy.cs:35-39`). İki komutlu ham bir push ile
  (`refs/heads/main` + `!refs/heads/main`) **herhangi bir branch'e force push** yapabilir;
  üstelik bu değişiklik push günlüğüne girmediği için Pushes sayfasından geri alınamaz.
- **Yazma yetkili normal kullanıcı (Y1 ile birlikte):** Branch kuralıyla korunan veya yalnızca
  PR ile değişen branch'lere (ör. `main`) doğrudan force push yapabilir; kural/onay mekanizması
  tamamen devre dışı kalır ve işlem kaydedilmez.

**Öneri (en küçük etkili düzeltme):**
1. Ref adlarını git'in `check-ref-format` kurallarına göre doğrulayın; yalnızca tam `refs/...`
   adlarını kabul edin (`!`, `^`, boşluk, `..` vb. reddedilsin) ve geçersizse tüm isteği 400 ile
   reddedin.
2. **Reddedilen komutları git'e göndermeyin:** `push.Raw` yerine yalnızca izin verilen komutları
   içeren pkt-line başlığını yeniden kodlayıp gönderin (böylece red `hideRefs` semantiğine
   bağlı kalmaz). Alternatif olarak `hideRefs` değerlerini `^` ile sabitleyin ve `!`/`^` ile
   başlayan adları baştan reddedin.
3. Git'in gerçekten yalnızca izin verilen ref'leri güncellediğini doğrulayın (rapor/ref
   karşılaştırması) ve beklenmeyen bir güncelleme varsa bunu en azından kaydedin/uyarın.
4. Regresyon testi ekleyin: `!refs/heads/main` içeren ham push, agent token ile `main` push'u.

---

## Yüksek

### Y1 — `PushCommands` NUL sonrası yetenekleri ayrıştırıyor; git ile C# farklı `atomic` görüyor
> **Durum: DÜZELTİLDİ** — `57bb61e`: NUL sonrası yetenekler artık git ile aynı okunuyor, belirsiz olan reddediliyor.


**Dosyalar:** `src/JustGitNet/Git/PushCommands.cs:48-56`

**Sorun:** İlk paketteki `\0` sonrası yetenek listesi `Split(' ', '\n')` ile bölünüyor; C# string'i
sonraki NUL'ları koruyor. Git'in `receive-pack` tarafı yetenek listesini C string'i olarak okur ve
**ilk NUL'da durur**. Örneğin `...refs/heads/main\0report-status\0 atomic` için:
- C#: `["report-status\0", "atomic"]` → `atomic = true`
- Git: `"report-status"` → atomik değil

Aynı fark `side-band-64k` ve `push-options` için de geçerli (yanlış `side-band` algısı rapor
ayrıştırmasını bozar; `SettleAsync` tahmini `GuessLandedAsync` yoluna düşer).

**Etki / Senaryo:** Bu fark **K1'in normal kullanıcı varyantını** mümkün kılar: C# `atomic=true`
sanıp reddedilen ref'lere `!refs/...` negasyon komutunu ekler (`PushPolicy.cs:80-85`), git ise
atomik olmayan modda çalıştırıp hedef branch'i günceller. Branch kuralları, PR zorunluluğu ve
force kısıtları aşılır; push kaydedilmez.

**Öneri:** Yetenek bölümünü ikinci NUL'da kesin (`var caps = line[(end+1)..]; if (caps.IndexOf('\0') is var n and >= 0) caps = caps[..n];`)
veya birden fazla NUL içeren komut paketini `InvalidDataException` ile reddedin. Ref adı
doğrulaması (K1) bu tür paketleri zaten büyük ölçüde engeller.

---

## Orta

### O1 — Agent token'ı `agent/*` dışındaki branch'lerden PR açabiliyor
> **Durum: DÜZELTİLDİ** — `2ad5aa8`: agent token'ı yalnızca `agent/` branch'lerinden PR açabiliyor.

**Dosyalar:** `src/JustGitNet/Mcp/McpTools.cs:602-629`, `src/JustGitNet/Data/Entities.cs:42-43`

`OpenPullRequestAsync` kaynak branch'i `ListBranchesAsync` içinden bulur ve agent token için
`refs/heads/agent/` ön ekini **kontrol etmez**; bu sınır yalnızca `PushPolicy`'de (push için)
uygulanır. `TokenRights.Agent` token'ı `main` veya başka bir geliştiricinin branch'inden PR açabilir,
başlık/açıklama/reviewer bildirimi üretebilir. Push/merge/onay yapamaz; etki PR durumu ve
bildirim manipülasyonudur.
**Öneri:** `call.Login.Rights == TokenRights.Agent` iken `source.Name.StartsWith(AccessToken.AgentBranches, StringComparison.Ordinal)`
şartı koyun ve MCP testi ekleyin.

### O2 — Git sürümü zorunlu kılınmıyor; eski git'te SSRF korumaları sessizce kayboluyor
> **Durum: DÜZELTİLDİ** — `cddd803`: 2.40'tan eski git ile sunucu açılmıyor.

**Dosyalar:** `src/JustGitNet/Outside/RemoteGit.cs:34-69`, `src/JustGitNet/Startup.cs:31-48`, `README.md` (git 2.40+ şartı)

`RemoteGit` tüm güvenlik ayarlarını (`http.followRedirects=false`, `http.curloptResolve` ile DNS
pinning, `http.proxy=""`, `credential.helper=""`, token için `http.extraHeader`) yalnızca
`GIT_CONFIG_COUNT` / `GIT_CONFIG_KEY_n` / `GIT_CONFIG_VALUE_n` ortam değişkenleriyle veriyor; bu
mekanizma **git 2.31+** gerektirir. `Startup.RequireGitAsync` yalnızca `git --version` çıkış koduna
bakıyor. Git 2.29/2.30 gibi eski bir sürümde tüm bu ayarlar yok sayılır: import/mirror sırasında
`OutsideGuard`'ın izin verdiği bir dış sunucu `302` ile `http://169.254.169.254/...` gibi iç
adreslere yönlendirebilir veya DNS rebinding ile iç ağa erişilebilir; token da git'e ulaşmaz.
**Öneri:** Başlangıçta sürümü ayrıştırıp 2.40'ın (en azından 2.31'in) altındaysa açık hata mesajıyla
durdurun; kritik ayarları mümkünse `-c` argümanlarıyla da geçirin.

### O3 — Tüm özel ağlardan gelen `X-Forwarded-*` / `CF-Connecting-IP` başlıklarına güveniliyor
> **Durum: DÜZELTİLDİ** — `2ad5aa8` ve `ff7bd0d`: varsayılan olarak yalnızca aynı makinedeki proxy'ye güveniliyor, diğerleri `TrustedProxyNetworks` ile yazılıyor.

**Dosyalar:** `src/JustGitNet/Accounts/ClientIp.cs:10-18, 34-47`, `src/JustGitNet/Program.cs:47-56`, `src/JustGitNet/Accounts/LoginThrottle.cs:14-25`

Varsayılan `TrustedProxyNetworks` `127/8, 10/8, 172.16/12, 192.168/16, ::1, fc00::/7` ağlarının
tamamı. Aynı ağdaki (LAN, Docker/K8s pod ağı, VPN) herhangi bir istemci `X-Forwarded-For` veya
`X-Original-For` yoksa `CF-Connecting-IP` başlığını değiştirerek `LoginThrottle` anahtarını
(`kullanıcı, IP`) her istekte değiştirebilir → **5 deneme sınırı sınırsız parola denemesine döner**;
loglardaki IP ve `X-Forwarded-Proto` da sahtelenebilir. (README bu varsayılanı belgeliyor ama
risk gerçek.)
**Öneri:** Varsayılanı yalnızca loopback yapın; özel ağlar için açık `TrustedProxyNetworks`
yapılandırması isteyin. `CF-Connecting-IP`'yi yalnızca yapılandırılmış Cloudflare aralıklarından kabul
edin; mümkünse proxy'de istemci başlıklarını temizleyin.

### O4 — Login throttle yalnızca `(kullanıcı, IP)` çifti başına; IP/genel sınır yok, bellek büyüyebilir
> **Durum: DÜZELTİLDİ** — `2ad5aa8`: kullanıcı ve adres başına geniş sınırlar, sayaç sayısına üst sınır.

**Dosyalar:** `src/JustGitNet/Accounts/LoginThrottle.cs:14-43, 53-70`, `src/JustGitNet/Accounts/AccountService.cs:34-58`

Tek IP'den binlerce farklı kullanıcı adına 5'er deneme yapılabilir (password spraying); her biri
decoy hash'e karşı PBKDF2 çalıştırır. Bilinmeyen kullanıcı adları `_counters` sözlüğüne 15 dakika
yaşayan kayıt ekler; temizlik dakikada bir yapılır. Tek hesaba dağıtık IP'lerden sınırsız deneme
zaten tasarım gereği mümkün.
**Öneri:** IP başına ve/veya genel bir deneme sınırı ekleyin, sözlük boyutunu sınırlayın, throttled
durumda pahalı doğrulamayı çalıştırmayın.

### O5 — Markdown ayrıştırıcısı PR yorumlarında kalıcı CPU DoS'a yol açıyor
> **Durum: DÜZELTİLDİ** — `2ad5aa8` ve `c582f10`: Markdown ayrıştırıcısının adım bütçesi var, bir sayfadaki bütün yorumlar aynı bütçeyi paylaşıyor.

**Dosyalar:** `src/JustGitNet/Web/Markdown.cs:487-519, 568-634, 685-722`, `src/JustGitNet/Repos/PullService.cs:70, 74, 628-633`, `src/JustGitNet/Pages/Repo/Pull.cshtml.cs:101`

Her `[` için `ReadLink` ileriye en fazla `MaxSpan = 1000` karakter tarar; `*`, `_`, `~` ve `` ` ``
için de benzer ileri taramalar var. 20.000 karakterlik `[` dizisi tek yorumda ~20M iterasyon
yapar ve bu **her sayfa görüntülemesinde** her yorum için yeniden hesaplanır (`PullModel.Format`
her GET'te çağrılır). 1000 olay sınırına kadar yorum yazılabilen bir PR, tüm kullanıcılar için
sayfayı yanıtlanamaz hâle getirebilir (okuma yetkisi yeterli).
**Öneri:** İleri taramaları `IndexOf`/önbellek ile O(n) yapın veya toplam adım bütçesi koyun;
biçimlendirilmiş HTML'i yazma anında üretip saklayın; `MaxSpan`'ı düşürün.

### O6 — PR `Events × Calls` kartezyen include'u + sınırsız mention ekleme (DB/bellek amplifikasyonu)
> **Durum: DÜZELTİLDİ** — `cddd803`: sorgu bölündü, çağrılar tek transaction'da ekleniyor.

**Dosyalar:** `src/JustGitNet/Repos/PullService.cs:119-122, 300-316, 628-632`, `src/JustGitNet/Data/AppDbContext.cs:81, 94`

`FindAsync` iki koleksiyonu (`Events`, `Calls`) tek sorguda JOIN'ler; `AsSplitQuery` yok → satır
sayısı `#Events × #Calls` (1000 olaya kadar). Ayrıca her `@isim` için ayrı `ExecuteSqlAsync`
INSERT'i çalışır ve mention/PullCall sayısında sınır yok; bir yorumda yüzlerce kişi etiketlenebilir.
**Öneri:** `AsSplitQuery()` veya ayrı sorgular kullanın; mention'ları tek toplu SQL ile ekleyin ve
PR başına mention/PullCall sınırı koyun.

### O7 — Global 4 yuvalı `JobQueue` yavaş import/mirror ile süresiz açlığa sokulabilir
> **Durum: DÜZELTİLDİ** — `2ad5aa8`: iş türü başına 4 yer, uzak sunucuya 3 saat sınırı, kullanıcı başına 2 içe aktarma.

**Dosyalar:** `src/JustGitNet/Outside/JobQueue.cs:12-13, 17, 101-143`, `src/JustGitNet/Outside/ImportService.cs:155-182`, `src/JustGitNet/Outside/RemoteGit.cs:42-43`

Import, mirror, webhook ve bakım aynı 4 izinli `SemaphoreSlim`'i paylaşır. Import'larda toplam süre
sınırı yok; `http.lowSpeedLimit=100` B/s + 60 sn eşiği ve `ls-remote` neredeyse sınırsız. Herhangi bir
kayıtlı kullanıcı (veya mirror sahibi) 4 yavaş/trickle import başlatıp webhook, mirror ve
maintenance işlerini süresiz bekletebilir.
**Öneri:** İş başına toplam süre ve bağlantı/DNS zaman aşımı; kullanıcı/repo başına eşzamanlı import
sınırı; webhook/mirror/bakım için ayrılmış yuvalar veya ayrı kuyruk.

### O8 — Merge yarış durumları: bayat kaynak ucu ve merge/close tutarsızlığı
> **Durum: DÜZELTİLDİ** — `cddd803`: merge'den hemen önce kaynak ucu ve PR durumu yeniden okunuyor.

**Dosyalar:** `src/JustGitNet/Repos/PullService.cs:698-766, 823-855`, `src/JustGitNet/Pages/Repo/Pull.cshtml.cs:186-206`

- `MergeAsync`, `FindAsync`'in istek başında okuduğu `source.Tip`'i kullanır; merge oluşturulmadan
  hemen önce kaynak branch yeniden okunmaz/doğrulanmaz. O aralıkta gelen yeni commit'ler merge
  dışı kalırken PR "Merged" işaretlenir.
- `MergeAsync` hedef ref'i taşıdıktan sonra `EndAsync` sonucunu yok sayar. Aynı anda `CloseAsync`
  kazanırsa merge commit'i hedefte kalır ama PR "Closed" olur, `MergeId`/`Merged` olayı oluşmaz;
  yeniden açmak da "merge edilecek bir şey yok" hatası verir.
**Öneri:** `MergeAsync` içinde kaynak ucu yeniden okuyup `seen` ile karşılaştırın (veya CAS);
`EndAsync` sonucunu kontrol edip çakışmada durumu uzlaştırın; DB güncellemesini ref güncellemesiyle
tek işlem/karşılaştırma-değiştirme mantığına bağlayın.

### O9 — Zorunlu kontroller herhangi bir yazma token'ı ile sahte/üzerine yazılabilir (README'de kısmen belgeli)
> **Durum: DÜZELTİLDİ** — `ff7bd0d`: PR'ı açanın ve son commit'i push'layanın bildirdiği sonuç sayılmıyor (repo sahibi ve yönetici hariç); başkasının sonucunun üzerine yazılamıyor.

**Dosyalar:** `src/JustGitNet/Api/StatusEndpoint.cs:57-60`, `src/JustGitNet/Repos/CheckService.cs:20-68`, `src/JustGitNet/Repos/PullService.cs:177-183`

`POST /api/v3/repos/.../statuses/{commit}` yalnızca `TokenRights.Write` + repo Write istiyor.
Her kullanıcı kendine varsayılan olarak Write token açabilir. `CheckService.SaveAsync` aynı
`(repo, commit, context)` sonucunu **her yazan kullanıcı için üzerine yazar**; PR yazarı/approver/pusher
kendi PR'ının `build` kontrolünü `success` yapabilir veya başkasının sonucunu `failure`'a çevirebilir.
README (satır ~290-291) "her yazabilen token gönderebilir, hatalardan korur, meslektaştan değil"
diyor; ancak kural "kontrol geçmeden merge yok" vaat ettiğinden tasarımın bilinçli sınırı olsa da
yanlış güven verebilir.
**Öneri:** Kontrol raporlayıcıları için güvenilir token/rol (owner/admin veya ayrı "reporter" izni)
tanımlayın; en azından PR yazarı ve son pusher'ın raporunu reddedin, farklı kullanıcının sonucunu
ezmeyin.

### O10 — Secret taraması binary, UTF-16 ve >10 MB dosyaları atlıyor
> **Durum: DÜZELTİLDİ** — `ff7bd0d`: binary, UTF-16 ve 10 MB'tan büyük dosyalar da taranıyor. Zip gibi sıkıştırılmış dosyaların içine bakılmıyor.

**Dosyalar:** `src/JustGitNet/Git/SecretScanner.cs:39-43`, `src/JustGitNet/Git/SecretScan.cs:82-143`, `src/JustGitNet/Repos/EditService.cs:83`

Tarama `git log -p` metnini inceler. Git, ilk 8000 baytta NUL olan blob'ları "Binary files differ"
diye yazar; `core.bigFileThreshold=10m` nedeniyle >10 MB dosyalar da içeriksiz geçer. UTF-16LE/BE
dosyalar (Notepad "Unicode", PowerShell `Out-File -Encoding Unicode`) her ASCII karakterde NUL
içerdiği için hiç taranmaz. Agent token'ları `-o sifre-degil` kullanamadığından bilinçli bir agent
bu yolla secret'ı geçirebilir.
**Öneri:** Yeni blob'ları (`diff-tree --raw`/`rev-list --objects`) `git cat-file --batch` ile
bayt düzeyinde okuyup UTF-8/UTF-16 çözümleyin; en azından `--text` ve boyut sınırlı akışla tarayın.
`EditService`/`PullService` akışlarındaki `IsCut` kontrolünü de ekleyin (bkz. D21).

### O11 — Secret tarama zaman aşımında fail-open (kabul ediliyor)
> **Durum: DÜZELTİLDİ** — `ff7bd0d`: tarama 5 dakikada bitmezse push reddediliyor. İnsan `-o sifre-degil` ile geçebilir, agent geçemez.

**Dosyalar:** `src/JustGitNet/Git/SecretScanner.cs:44-65`, `src/JustGitNet/Git/SecretGate.cs:142-147`

60 sn'lik `TimeLimit` dolunca taranmamış kısım yok sayılır; `Findings.Count == 0` ise push
**kabul edilir** ve kullanıcıya yalnızca bilgi mesajı verilir. `git log`'un sırası commit
tarihlerine bağlıdır (saldırgan kontrolünde): secret'ı en eski tarihli commit'e koyup 60 sn'yi
aşacak gürültü eklemek taramayı atlatır. `-o sifre-degil` bir yetişkin tarafından açıkça
kullanılabilirken sessiz fail-open gereksiz risk.
**Öneri:** `IsCut && Findings.Count == 0` durumunu "doğrulanamadı" sayıp reddedin (`git push -o sifre-degil`
ile bilinçli geçiş zaten loglanıyor); agent token'ları için kesinlikle kabul etmeyin.

### O12 — Pre-receive hook çalışmazsa secret taraması sessizce devre dışı kalıyor
> **Durum: DÜZELTİLDİ** — `ff7bd0d`: hook her açılışta deneniyor; git onu çalıştırmıyorsa sunucu açılmıyor.

**Dosyalar:** `src/JustGitNet/Git/GitHttpEndpoints.cs:189-194`, `src/JustGitNet/Git/SecretGate.cs:65-83`, `src/JustGitNet/Startup.cs:17`

`WasAsked == false` olduğunda push çoktan gerçekleşmiştir; yalnızca `LogError` yazılır. Veri klasörü
`noexec` bağlıysa (yaygın) veya `sh` yoksa hook hiç çalışmaz ve **tüm push'lar** taranmadan geçer.
**Öneri:** Başlangıçta hook'un çalıştırılabilirliğini test edin (ör. sahte `JUSTGITNET_GATE` ile
çalıştırıp beklenen ret kodunu doğrulayın); çalışmıyorsa net hatayla durun veya push'ları reddedin.

### O13 — Windows'ta büyük/küçük harf varyantlı silme, varsayılan branch korumasını aşıyor
> **Durum: DÜZELTİLDİ** — `ff7bd0d`: Windows ve macOS'ta var olan bir branch ya da tag'in farklı harfli yazımına push ve silme reddediliyor.

**Dosyalar:** `src/JustGitNet/Git/PushPolicy.cs:41-51, 66-69`, `src/JustGitNet/Git/GitHttpEndpoints.cs:144-166`

`refs/heads/MAIN` silme isteği `BranchPattern`/`PushPolicy` tarafından `main` kurallarıyla
eşleşir (case-insensitive), ancak git'in `receive.denyDeleteCurrent` kontrolü `strcmp` ile
byte-exact'tir. Case-insensitive NTFS'te `refs/heads/MAIN` silmek `main` dosyasını siler. Force
yetkisi olan (owner/admin/CanForce) kullanıcı varsayılan branch'i silebilir. (`progress.md`'de
benzer "dev/DEV" notu da var.)
**Öneri:** Varsayılan branch (ve mevcut ref'ler) karşılaştırmasını `OrdinalIgnoreCase` yapıp
silme/güncellemeyi reddedin; mevcut olmayan büyük/küçük harf varyantlarını kanonikleştirin.

### O14 — Kimliği doğrulanmış git HTTP DoS: sınırsız git süreci + her okumada sıfırlanan idle timeout
> **Durum: DÜZELTİLDİ** — `cddd803`: kullanıcı başına aynı anda 8 git isteği (40'ı bekler, fazlası `429`), istek gövdesine toplam 6 saat sınırı. `c582f10`: bütün kullanıcılar birlikte aynı anda en çok 32 git isteği.

**Dosyalar:** `src/JustGitNet/Git/GitHttpEndpoints.cs:88-121, 304-324`, `src/JustGitNet/Git/LimitedStream.cs:21-33`, `src/JustGitNet/Program.cs:176`

Git HTTP uç noktalarında eşzamanlılık/sıklık sınırı yok (MCP'de var, git'te yok). Salt okuma
token'ı bile çok sayıda `upload-pack`/`receive-pack` isteği açıp her okumada `IdleTimeout`'u
yenileyen bir bayt akışıyla (slowloris) süreçleri/IP'leri süresiz tutabilir; `receive-pack`
ayrıca `PushLog`'un tuttuğu hidden ref'leri ve stream tamponunu bağlar.
**Öneri:** Global/repo başına eşzamanlılık sınırlayıcı (429/kuyruk), istek başına toplam süre üst
sınırı, token/IP başına hız sınırı; `LimitedStream`'de toplam süre veya daha düşük bütçe.

### O15 — Veri klasörü, SQLite DB, Data Protection anahtarları ve yedek geçici dosyaları varsayılan izinlerle oluşturuluyor
> **Durum: DÜZELTİLDİ** — `ff7bd0d`: veri klasörü `0700` yapılıyor, içindekilere başka kullanıcı ulaşamıyor.

**Dosyalar:** `src/JustGitNet/Startup.cs:15-16`, `src/JustGitNet/Program.cs:42-44`, `src/JustGitNet/Backup/BackupService.cs:38, 136-145, 157`, `Containerfile:10-12`

`Directory.CreateDirectory` ve SQLite/DataProtection dosyaları süreç umask'ına bırakılıyor (tipik
`0755`/`0644`); `keys/` altındaki XML anahtarları oturum çerezi/antiforgery sahteciliğine ve
`SecretBox` şifrelerinin çözülmesine izin verir. `tmp/backup-*` ve `tmp/restore-*` (özellikle
yarıda kesilen restore) hassas kopyalar bırakır; `DeleteLeftovers` yalnızca `backup-*` siliyor.
Container dışı kurulumlarda (README `dotnet publish` desteği) başka yerel kullanıcılar okuyabilir.
**Öneri:** Unix'te `DataPath`/`ReposPath`/`HooksPath`/`KeysPath`/`tmp` için `0700`, DB/anahtar/yedek
dosyaları için `0600` uygulayın; `Containerfile`'da `chmod 700 /data`; `restore-*` artıklarını
temizleyin.

### O16 — Canlı SQLite WAL moduna alınmıyor; `admin backup` yazmaları bloke edebiliyor
> **Durum: FALSE POSITIVE** — Veritabanı zaten WAL modunda; çalışan sunucuda `PRAGMA journal_mode` `wal` döndü.

**Dosyalar:** `src/JustGitNet/Program.cs:39-40`, `src/JustGitNet/Backup/BackupService.cs:271-272`, `src/JustGitNet/Repos/StorageService.cs:64`

Bağlantı yalnızca `Data Source=...`; canlı DB'de `PRAGMA journal_mode=WAL` yok (restore edilen
kopyada var). Varsayılan rollback-journal modunda okuma/yazma serileşir; `VACUUM INTO` tüm DB
kopyalanana kadar okuma işlemi tuttuğundan README'deki "uygulama çalışmaya devam eder" vaadi
yazma isteklerinde `SQLITE_BUSY`/gecikmeye dönüşebilir.
**Öneri:** Başlangıçta/bağlantı açılışında `PRAGMA journal_mode=WAL; PRAGMA busy_timeout=...`
uygulayın ve canlı DB'nin `wal` olduğunu doğrulayan test ekleyin.

---

## Düşük

### D1 — Oturum çerezi yalnızca istek HTTPS görünüyorsa `Secure`; HSTS/HTTPS yönlendirmesi yok
> **Durum: KISMEN DÜZELTİLDİ** — `1f6bbb7`: `PublicUrl` `https://` ile başlıyorsa, proxy bildirmese de çerez `Secure` oluyor. HSTS ve yönlendirme proxy'nin işi.

`src/JustGitNet/Accounts/Session.cs:24-33`, `src/JustGitNet/Web/SecurityHeaders.cs:5-15`, `src/JustGitNet/Program.cs:146-172`
Cookie `SameAsRequest` + 14 gün kalıcı (`IsPersistent = true`). Proxy TLS sonlandırıp
`X-Forwarded-Proto` iletmezse veya doğrudan HTTP erişilirse çerez `Secure` olmadan gider. HSTS yok.
**Öneri:** HTTPS kurulumlarda `SecurePolicy.Always`, HSTS ve HTTP→HTTPS yönlendirmesi; `__Host-`
öneki; README'de proxy yapılandırmasını netleştirin.

### D2 — Güvenlik başlıkları hata sayfalarında kayboluyor
> **Durum: DÜZELTİLDİ** — `cddd803`: başlıklar yanıt başlarken ekleniyor, hata sayfasında da var.

`src/JustGitNet/Program.cs:147-149`, `src/JustGitNet/Web/SecurityHeaders.cs:8-15`
`UseSecurityHeaders`, `UseExceptionHandler`/`UseStatusCodePagesWithReExecute` öncesinde; yeniden
çalıştırma `Response.Clear()` sonrası başlıkları tekrar eklemiyor. Hata sayfalarında CSP/nosniff yok.
**Öneri:** Middleware'i sonrasına alın veya `Response.OnStarting` ile ekleyin.

### D3 — `PublicUrl` boşken URL'ler `Host` başlığından türetiliyor; `AllowedHosts: "*"`
> **Durum: BELGELENDİ** — `1f6bbb7`: README, webhook kullanılıyorsa `PublicUrl` ayarlanmasını söylüyor. Ayarlanmadığında adres hâlâ istekten alınıyor.

`src/JustGitNet/AppOptions.cs:18-23`, `src/JustGitNet/appsettings.json:9,15`, `src/JustGitNet/Outside/PushEvents.cs:14-17, 67`, `src/JustGitNet/Mcp/McpEndpoint.cs:25-27`
Webhook payload'larındaki `clone_url`/`html_url`/`compare`, clone komutları, MCP URL'si ve anonim
`/mcp/SKILL.md` içeriği `request.Host`'u yansıtır. Proxy/vhost yanlış yapılandırmasında saldırgan
host'u payload'a girebilir; CI `clone_url`'ı takip ederse yanlış sunucuya gider.
**Öneri:** Üretimde `PublicUrl` zorunluluğu/Host filtering; anonim skill içeriğini yapılandırılmış
adresten üretin.

### D4 — Şifre değiştirmede mevcut şifre için deneme sınırı yok
> **Durum: DÜZELTİLDİ** — `cddd803`: 5 hatalı denemeden sonra 15 dakika bekleniyor.

`src/JustGitNet/Accounts/AccountService.cs:109-119`
Çalınmış oturum çereziyle mevcut şifre PBKDF2 ile sınırsız denenebilir (`progress.md`'de bilinen
konu).
**Öneri:** `LoginThrottle`'ı burada da uygulayın veya kısa süreli yeniden kimlik doğrulama isteyin.

### D5 — Erişim token adı kontrol karakteri/satır sonu kabul ediyor
> **Durum: DÜZELTİLDİ** — `2ad5aa8`: kontrol karakterli token adı reddediliyor.

`src/JustGitNet/Accounts/AccessTokenService.cs:45-51, 76`, `src/JustGitNet/Mcp/McpTools.cs:600`
Ad `PullRequest.Agent`/`PullEvent.Agent`/`Push.Agent` olarak saklanıyor, MCP çıktısında
`--- {agent} ...` başlıklarında ve denetim kaydında satır enjeksiyonuna yol açabilir; sahte
`Co-authored-by`/onay satırları oluşturulabilir (HTML tarafı Razor ile kaçışlı).
**Öneri:** `name.Any(char.IsControl)` reddedin; görünür karakter kümesi sınırlayın; çıktıda
satır sonlarını temizleyin.

### D6 — Devre dışı bırakılmış kullanıcıların onayları hâlâ sayılıyor
> **Durum: DÜZELTİLDİ** — `2ad5aa8`: devre dışı kullanıcının onayı sayılmıyor.

`src/JustGitNet/Repos/PullService.cs:170-172`
`writers` sorgusunda `u.IsActive` filtresi yok (`AccessService.ListReadersAsync`'te var). Devre dışı
bırakılan (ör. ele geçirilmiş) hesabın eski onayı merge şartını karşılamaya devam ediyor; olumsuz oyu
da kalıcı engel olabiliyor.
**Öneri:** `u.IsActive` ekleyin.

### D7 — Squash merge, PR açıklamasındaki trailer'ları olduğu gibi commit mesajına taşıyor
> **Durum: DÜZELTİLDİ** — `cddd803`: açıklamadaki `...-by:` satırları alıntıya çevriliyor.

`src/JustGitNet/Repos/PullService.cs:728-736`, `src/JustGitNet/Git/CoAuthors.cs:36-50`
Açıklamanın son paragrafına yazılan `Co-authored-by:` / `Signed-off-by:` satırları, gerçek yan
yazarların önüne eklenir → kimlik sahteciliği (düşük etki, kullanıcı squash merge'e basmalı).
**Öneri:** Kullanıcı metninden trailer benzeri satırları ayıklayın veya açıklamayı ayrı/quote'lu
paragrafa koyun.

### D8 — "İnceleyenleri temizle" işlemi NullReferenceException (500) veriyor
> **Durum: FALSE POSITIVE** — Denendi: bütün inceleyenler kaldırılınca dizi `null` değil boş geliyor, 302 dönüyor ve inceleyenler siliniyor.

`src/JustGitNet/Pages/Repo/Pull.cshtml.cs:173-174`, `src/JustGitNet/Repos/PullService.cs:269-297`, `src/JustGitNet/Pages/Shared/_Reviewers.cshtml:7`
Tüm onay kutuları boşaltılınca form `reviewer` alanı göndermez; non-nullable `string[] reviewer`
null bağlanır ve `SetReviewersAsync` içinde `usernames.Count` patlar. (Açma akışında `?? []`
guard'ı var, burada yok.)
**Öneri:** Parametreyi `string[]?` yapıp `reviewer ?? []` geçirin; ilgili testi ekleyin.

### D9 — `AccessLevel` enum model binding'i keyfi sayısal değerleri kabul ediyor
> **Durum: FALSE POSITIVE** — Denendi: tanımsız değer (`level=7`) 400 alıyor, hiçbir şey kaydedilmiyor.

`src/JustGitNet/Pages/Repo/Settings.cshtml.cs:88-94`, `src/JustGitNet/Access/PermissionService.cs:30-44`, `src/JustGitNet/Access/AccessService.cs:101-103`
`level=2`/`-1` gibi değerler `(AccessLevel)n` olarak bağlanıp DB'ye yazılıyor. Yetki yükseltmesi
yok (`Write` dışı Read sayılıyor) ama tutarsız kayıt/denetim metni oluşuyor.
**Öneri:** Değeri string bağlayıp yalnızca `Read`/`Write` eşleyin veya `Enum.IsDefined` doğrulayın.

### D10 — GET istekleri kullanıcı durumunu değiştiriyor (okundu işareti / yolculuk durakları)
> **Durum: BİLİNÇLİ TERCİH** — Yalnızca kullanıcının kendi "okundu" işareti değişiyor.

`src/JustGitNet/Pages/Repo/Pull.cshtml.cs:107-118` (`waiting.LookAsync`), `src/JustGitNet/Repos/WaitingService.cs:107-132`, `src/JustGitNet/Pages/Shared/_Layout.cshtml:3-4`, `src/JustGitNet/Learning/Journey.cs:78-97`
PR sayfasının GET'i "sizi bekleyenler" öğesini okundu işaretler; `_Layout` her sayfa render'ında
`TakeNewAsync` ile `IsSeen` günceller. SameSite=Lax çerezle üst düzey çapraz-site linki/prefetch
bildirimleri tüketebilir (yalnızca kullanıcının kendi durumu).
**Öneri:** `LookAsync`'i POST'a taşıyın veya prefetch/navigasyon ayrımı yapın.

### D11 — `SecretBox.Open` `FormatException` yakalamıyor; çağıranlar try dışında çağırıyor
> **Durum: FALSE POSITIVE** — Denendi: `Open` bozuk metinde hata fırlatmıyor, `null` dönüyor.

`src/JustGitNet/Outside/SecretBox.cs:17-27`, `src/JustGitNet/Outside/MirrorService.cs:155-175`, `src/JustGitNet/Outside/WebhookSender.cs:51-79`
Bozuk base64 `ProtectedToken`/`ProtectedSecret` `FormatException` fırlatır; `MirrorService` ve
`WebhookSender` bunu `box.Open` sonrasındaki try bloğuna girmeden çağırdığı için `LastError`/retry
mekanizması çalışmaz.
**Öneri:** `Open` içinde `FormatException`/`ArgumentException` yakalayıp `null` dönün veya çağrıyı
try içine alın.

### D12 — Yedek geri yükleme atomik değil; bozuk DB'de temiz hata yerine çökme; boyut sınırı yok
> **Durum: DÜZELTİLDİ** — `cddd803`: repolar ve veritabanı tek adımda yerine konuyor, olmazsa geri alınıyor; bozuk veritabanı temiz hata veriyor.

`src/JustGitNet/Backup/BackupService.cs:150-186, 190-231, 233-273`, `src/JustGitNet/Backup/BackupCommands.cs:18-22, 75-94`
- Repolar tek tek taşınıp DB en son taşınıyor; taşıma ortasında hata/crash'te kısmi `repos/` kalır
  ve boş klasör kontrolü yeni denemeyi reddeder.
- `UnpackAsync` toplam açılmış bayt/sayı/entry sınırı koymuyor → küçük gzip bombası diski doldurabilir;
  `manifest.json` tamamen belleğe okunuyor.
- `ListReposAsync` `int.Parse`/`Split` hatalarını `BackupException`'a çevirmiyor; bozuk yedekte
  yakalanmamış `FormatException`/`IndexOutOfRangeException` CLI'yi stack trace ile düşürüyor.
- `restore-*` geçici klasörleri hiç temizlenmiyor (D15/O15 ile ilgili).
**Öneri:** Staging + rollback, toplam boyut/entry bütçesi, ayrıştırma hatalarını sarmalayın.

### D13 — Yedek dosyası bütünlük kontrolü var, kimlik doğrulama (imza/HMAC) yok
> **Durum: BİLİNÇLİ TERCİH** — README, yedeğin sunucu kadar korunmasını söylüyor.

`src/JustGitNet/Backup/BackupService.cs:190-225, 233-273`, `src/JustGitNet/Backup/BackupManifest.cs:7-18`
gzip CRC/ISIZE ve DB `integrity_check` yalnızca bozulmayı yakalar; yedeği değiştirebilen biri
`app.db`'ye admin ekleyip CRC'yi yeniden hesaplayabilir. README yedeğin sunucu kadar korunmasını
söylüyor (bilinçli tehdit modeli) ancak ölçeklenen/paylaşılan depolarda risk.
**Öneri:** Operatör anahtarıyla HMAC/imza; en azından imzasız yedekte açık uyarı/onay isteyin.

### D14 — Webhook URL'leri (genelde bearer secret içerir) DB ve yedekte düz metin
> **Durum: DÜZELTİLDİ** — `cddd803`: adresin tamamı şifreli; açık olarak yalnızca sunucu adı duruyor. Eski kayıtlar ilk açılışta çevriliyor.

`src/JustGitNet/Outside/WebhookService.cs:40-48`, `src/JustGitNet/Backup/BackupService.cs:72`
İmza anahtarı `SecretBox` ile şifreli ama URL düz; Slack/Discord/CI URL'lerindeki token'lar yedek
veya DB sızıntısında açığa çıkar. Loglar yalnızca host yazıyor (iyi).
**Öneri:** URL'nin path/query kısmını da `SecretBox` ile şifreleyin veya yedeklerin bunları
içerdiğini açıkça belgeleyin.

### D15 — `JobQueue.Add` `false` dönüşü yok sayılıyor; import başlatma yarışı; boyut yalnızca `objects`
> **Durum: DÜZELTİLDİ** — `ff7bd0d`: başlatma tek transaction'da, kuyruk işi almazsa hata yazılıyor, boyuta bütün repo klasörü sayılıyor. "Sonsuza kadar sürüyor" iddiası yanlıştı: yarım kalanlar açılışta işaretleniyordu.

`src/JustGitNet/Outside/ImportService.cs:77-110, 174`, `src/JustGitNet/Outside/MirrorService.cs:79, 112-120`, `src/JustGitNet/Outside/JobQueue.cs:24-49`
Kuyruk dolu/kapanıyorsa `RepoImport.Error == null` kalır ve `IsRunningAsync` sonsuza kadar true
döner; `StartAsync` kontrolü ile satır ekleme atomik değil. Import boyut sınırı yalnızca `objects`
klasörüne bakıyor (refs/packed-refs/logs hariç).
**Öneri:** `Add` sonucunu kontrol edip hatayı kaydedin/geri alın; başlatmayı transaction/benzersizlik
ile koruyun; toplam repo boyutunu hesaba katın.

### D16 — Sayfa parametresi sınırsız `--skip` üretiyor
> **Durum: DÜZELTİLDİ** — `cddd803`: 100.000 commit'ten gerisi için git çağrılmıyor.

`src/JustGitNet/Git/GitReader.cs:110-128, 131-147`, `src/JustGitNet/Pages/Repo/Commits.cshtml.cs:76-78`, `src/JustGitNet/Mcp/McpTools.cs:432-433`
`page=42949672` gibi bir değer `--skip≈2.1e9` ile `git log`'u tüm geçmişi dolaşmaya zorlar.
**Öneri:** Sayfa/skip üst sınırı koyun, aşımda boş sayfa dönün.

### D17 — MCP metin dışı string argümanlarında uzunluk sınırı yok
> **Durum: DÜZELTİLDİ** — `cddd803`: ad ve yol argümanları en çok 4096 karakter.

`src/JustGitNet/Mcp/McpTools.cs:163-205, 620-621`, `src/JustGitNet/Repos/PullService.cs:285-294`
256 KB gövde içinde `path`/`ref`/`repository`/`reviewers` çok uzun olabilir; Windows'ta git process
başlatma sınırı aşılabilir, `reviewers` eşleştirmesi ve DB sorguları gereksiz yük üretir.
**Öneri:** Argüman başına makul uzunluk ve reviewer sayısı sınırı; ihlalde `Refusal`.

### D18 — Token doğrulaması/logu rate limit'ten önce; MCP ve status aynı limiter'ı paylaşıyor
> **Durum: DÜZELTİLDİ** — `cddd803`: MCP ve status sınırları ayrıldı, hatalı token log'u dakikada 30 satırla sınırlı.

`src/JustGitNet/Mcp/McpEndpoint.cs:100-116`, `src/JustGitNet/Api/StatusEndpoint.cs:30-44`
Geçersiz `jgn_...` token'ları DB sorgusu + uyarı logu üretir, sınırsız. Aynı kullanıcının agent
token'ı bütçeyi tüketirse CI status POST'ları 429 alır.
**Öneri:** Kimlik öncesi IP başına ucuz sınır/başarısız deneme throttle'ı; MCP ve status için ayrı
limiter veya token bazlı bölümleme.

### D19 — Yorum/olay üst sınırı transaction dışında; SQLite "write lock" yorumları yanıltıcı
> **Durum: DÜZELTİLDİ** — `ff7bd0d`: yorum sınırı artık yazma kilidi altında sayılıyor. DEFERRED iddiası yanlış: işlemler `BEGIN IMMEDIATE` ile açılıyor.

`src/JustGitNet/Mcp/McpTools.cs:708-724`, `src/JustGitNet/Repos/PullService.cs:628-633`, `src/JustGitNet/Access/PermissionService.cs:229-246`, `src/JustGitNet/Repos/RepoService.cs:36-38, 90-95`, `src/JustGitNet/Repos/CheckService.cs:51-68`
`CountAsync` sonra insert yarışında `MaxEvents`/`MaxAgentEvents` aşılabilir. `BeginTransactionAsync()`
SQLite'ta DEFERRED başlar; ilk okumadan sonra yazma kilidi alınmaz, eşzamanlı istekler iki kez
geçebilir (unique ihlali 500 veya kayıp güncelleme). Yorumlar "write lock burada alınır" diyor.
**Öneri:** `BEGIN IMMEDIATE` kullanın veya unique/koşullu güncellemelerle hataları kullanıcıya
döndürün; sayaç kontrollerini yazma transaction'ına alın.

### D20 — İptal edilen push'ta git erken öldürülüyor; `objects/incoming-*` ve yetim kept ref'ler temizlenmiyor
> **Durum: FALSE POSITIVE** — Hook, push'un tamamı geldikten sonra çalışıyor; yarım kalan karantina klasörünü git'in haftalık temizliği (`git gc`) siliyor.

`src/JustGitNet/Git/GitExchange.cs:9, 53-65, 124-129`, `src/JustGitNet/Git/SecretGate.cs:10, 44-51`, `src/JustGitNet/Repos/PushLog.cs:46-54`
Hook tarama sırasında (60 sn'ye kadar) istemci koparsa `LetGitCleanUpAsync` yalnızca 5 sn bekleyip
süreç ağacını öldürür; quarantine klasörü (`objects/incoming-*`) kalır. `PrepareAsync` içinde
`KeepAsync` sonrası hata olursa hidden ref'ler de kalır.
**Öneri:** Temizlik süresini gate süresine uygun artırın; başlangıç/bakımda bayat `incoming-*` ve
DB kaydı olmayan kept ref'leri süpürün; `PrepareAsync`'i try/finally ile sarın.

### D21 — Web düzenleme/öneri akışları nesneleri taramadan önce repoya yazıyor ve `IsCut`'ı yok sayıyor
> **Durum: DÜZELTİLDİ** — `cddd803`: nesneler taramadan sonra repoya giriyor; tarama yetişmezse kaydedilmiyor.

`src/JustGitNet/Repos/EditService.cs:75-92`, `src/JustGitNet/Repos/PullService.cs:479-492, 541-558`, `src/JustGitNet/Git/TreeEditor.cs:73-88`, `src/JustGitNet/Git/LineFixer.cs:52-76`
Reddedilen commit/blob'lar `git hash-object -w`/`commit-tree` ile depoya yazılmış olur (erişilemez
kalsa da secret diskte kalır). Tarama yalnızca `Findings.Count > 0` kontrol ediyor; `IsCut` yok sayılıyor.
**Öneri:** `TemporaryObjects`/geçici object dizini kullanıp yalnızca temizse taşıyın; `IsCut`'ı
push'taki gibi ele alın.

### D22 — Push yere indikten sonra `SettleAsync` içinde yakalanmamış istisnalar kitap tutmayı kesebiliyor
> **Durum: FALSE POSITIVE** — Git o komutta her zaman sayı döndürüyor.

`src/JustGitNet/Repos/PushLog.cs:117, 125, 137-158`, `src/JustGitNet/Git/GitHttpEndpoints.cs:180-187`
`int.Parse` `FormatException`'ı ve `events.Announce` içinden gelen istisnalar catch kapsamı dışında;
başarılı push istemciye hata olarak dönebilir, `FixHeadAsync`/PR/webhook güncellemeleri atlanır.
**Öneri:** `int.TryParse`, `Announce`/settle çağrılarını geniş try/catch ve log ile sarın.

### D23 — `ConflictSolver.Parse` dosya içeriğindeki sahte çakışma işaretleriyle karışabiliyor
> **Durum: DÜZELTİLDİ** — `cddd803`: iç içe başlangıç işareti görülünce web'de çözme önerilmiyor. `c582f10`: artakalan bitiş işaretinde de.

`src/JustGitNet/Git/ConflictSolver.cs:83-110`
Kaynak branch içeriği saldırgan kontrolünde; `<<<<<<< <targetSha>` / `>>>>>>> <sourceSha>` gibi
satırlar çakışma sınırlarını erkenden açıp kapatabilir. Yazma yetkili kullanıcı sonucu görüp
onayladığı için yetki yükseltmesi değil, içerik karışıklığı.
**Öneri:** Git'in gerçek çakışma bilgisini/benzersiz etiketleri kullanın veya ayrıştırma sonrası
git merge-tree sonucuyla doğrulayın.

### D24 — `LineTalk.FindAgain` tek satırlık alıntıyı yeterince ayırt edici olmadan kabul ediyor
> **Durum: DÜZELTİLDİ** — `1f6bbb7`: az şey anlatan tek satır, yalnızca satır numarası da aynıysa aynı satır sayılıyor.

`src/JustGitNet/Repos/LineTalk.cs:74-113`
`quoted.Count == 1` durumunda `Same == 1` olsa bile eşleşme kabul ediliyor; sonraki commit'te
aynı satırın üstüne benzer bir satır eklenirse yorum yanlış satıra bağlanabilir (gösterim hatası;
öneri uygulama `CommitId/FixStart` kullanıyor).
**Öneri:** Tek satırda da yeterli alfanümerik içerik/komşu bağlam şartı arayın.

### D25 — Liste/ana sayfa onay sayıları merge için geçerli olan kuralları uygulamıyor
> **Durum: DÜZELTİLDİ** — `cddd803`: listelerde yalnızca son commit'e verilen onaylar sayılıyor.

`src/JustGitNet/Repos/PullService.cs:104-116, 130-133`, `src/JustGitNet/Repos/WaitingService.cs:75-98`
`SummariseAsync`/`WaitingService.Judge` yazar olmayan/ pusher/eskimiş commit onaylarını da sayıyor;
merge `JudgeAsync` ise saymıyor. UX yanılgısı (yetki bypass'ı yok).
**Öneri:** Ortak bir değerlendirme yardımcısı paylaşın.

### D26 — `BranchPattern`'de `/` içermeyen joker önekler beklenenden geniş eşleşiyor
> **Durum: BİLİNÇLİ TERCİH** — Desen, README'de ve ayarlar sayfasında "bir başlangıç ve ardından `*`" olarak anlatılıyor.

`src/JustGitNet/Access/BranchPattern.cs:20-50, 62-65`
`release*` kuralı `releases`, `release-old` gibi branch'leri de kapsar; `main*` `main`'i de eşler.
UI metni `release/*` örneği veriyor.
**Öneri:** `*` sonrası `/` bekleyin veya bu davranışı doğrulayıp belgeleyin.

### D27 — Diff yolu ayrıştırması git'in C-quoted adlarını çözmüyor
> **Durum: DÜZELTİLDİ** — `cddd803`: tırnaklı adlar git'in yazdığı gibi çözülüyor.

`src/JustGitNet/Git/CommitDiff.cs:165-173`
`\t`, `\n`, `"` içeren dosya adları kaçışlı kalır; `TreeEditor.FindAsync`/`SayOnLineAsync` gibi
birebir yol karşılaştırmaları bu dosyalarda başarısız olur (güvenlik açığı değil, işlevsellik).
**Öneri:** Git'in C-quote kaçışlarını (`\a\b\t\n\v\f\r\"\\` ve sekizli) çözün.

### D28 — MCP çıktısında kontrol karakteri/satır sonu kaçışı yok; prompt-injection uyarısı eksik
> **Durum: DÜZELTİLDİ** — `cddd803`: satır sonu ve kontrol karakterleri temizleniyor, insan metni girintili, uyarıya yorum ve açıklamalar eklendi.

`src/JustGitNet/Mcp/McpTools.cs:788-792, 856-891`, `src/JustGitNet/Mcp/McpEndpoint.cs:77-80`, `src/JustGitNet/Mcp/AgentGuide.cs:21-29`
Dosya adları, commit/author bilgisi, kontrol `Name`/`Text`/`Link` alanları düz metin yapıya
kaçışsız ekleniyor; satır sonu içeren değerler `--- ...` başlıklarını taklit edebilir. Uyarı metni
check sonuçlarını kapsamıyor. README prompt injection riskini zaten kabul ediyor.
**Öneri:** `Answer.Add`/alan biçimlendirmede CR/LF ve kontrol karakterlerini normalize edin;
uyarıyı tüm kullanıcı kontrollü alanlara genişletin.

### D29 — Yedek geri yüklemede açılmış boyut/entry sınırı yok (gzip bombası)
> **Durum: DÜZELTİLDİ** — `cddd803`: boş diskten büyük girdi ve 64 MB'tan büyük liste reddediliyor.

`src/JustGitNet/Backup/BackupService.cs:190-231, 241`, `src/JustGitNet/Backup/WatchedStream.cs:4-49`
`CopyToAsync` sınırsız; `manifest.json` sınırsız belleğe okunuyor. Güvenilmeyen/bozuk yedeği
geri yükleten operatör diski doldurabilir.
**Öneri:** Toplam/entry başına bayt ve entry sayısı üst sınırı; manifest için akışlı/sınırlı okuma.

---

## Bilgi / Kod kalitesi ve küçük hatalar

- **[FALSE POSITIVE]** (Önerilen değişiklik yorumlardaki boş satırları silerdi; kod doğru.)
  **B1 — MCP satır filtresi yanlış değişkeni kontrol ediyor:** `src/JustGitNet/Mcp/McpTools.cs:792`
  `.Where(line => entry.Text.Length > 0)` → `.Where(line => line.Length > 0)` olmalı; boş satırlar
  atlanmıyor.
- **[DÜZELTİLDİ]** (`c582f10`: agent branch'in artık olmadığını öğreniyor.)
  **B2 — `ShowCommitAsync` null-forgiving yarışı:** `src/JustGitNet/Mcp/McpTools.cs:505-509`
  İkinci `FindCommitAsync` sonucu `!` ile açılıyor; branch arada silinirse `NullReferenceException`
  (500) oluşur, `Refusal` dönmek doğru olur.
- **[DÜZELTİLDİ]** (`1f6bbb7`: metin 200 karakteri aşmıyor. `Max` yalnızca kontrolü olan commit için çağrılıyor.)
  **B3 — `CheckService` küçük hataları:** `CheckService.cs:78` boş dizide `Max` fırlatıyor (çağıranlar
  şimdilik guard'lı); `SaveAsync` `Shorten` ile 200 sınırını 1 karakter aşabiliyor (`:46-49`).
- **[FALSE POSITIVE]** (Klasörler `IgnoreInaccessible` ile okunuyor, erişilemeyenler zaten atlanıyor.)
  **B4 — Depolama hata yönetimi:** `src/JustGitNet/Repos/StorageService.cs:36-67` klasör
  okuma/`Parallel.ForEach` istisnalarını yakalamıyor; `FolderSize.cs:13-36` yalnızca `IOException`
  yakalıyor (`UnauthorizedAccessException` admin Storage sayfasını 500 yapabilir).
- **[DÜZELTİLDİ]** (`1f6bbb7`)
  **B5 — `GZipStream` dispose edilmiyor:** `GitHttpEndpoints.cs:317-323` `OpenBody` içinde
  decompressor `LimitedStream`'e sarılıp bırakılıyor; native zlib kaynağı finalizer'a kalıyor.
- **[FALSE POSITIVE]** (Git tag mesajını NUL karakterinde kesiyor, kayma olmuyor.)
  **B6 — `GitReader.ListTagsAsync` NUL içeren tag mesajında kayıyor:** `GitReader.cs:77-104`
  chunk ayrıştırması bozulup `ArgumentOutOfRangeException` (500) üretebilir.
- **B7 — `AuthorizeAsync` `GuardAsync` dışında:** `GitHttpEndpoints.cs:75, 90, 109, 343-365`
  DB/iptal istisnaları git istemcisine HTML 500 olarak dönebilir.
- **B8 — Yinelenen kod / god-class:** `PullService.cs` ~760 satır; commit→tarama→push→kayıt→settle
  akışı `PullService.FixAsync/SolveAsync/MergeAsync` ve `EditService.SaveAsync` içinde tekrar
  ediyor. `Pull/Pushes/Settings/PullSolve` sayfalarındaki `ChangeAsync` desenleri de kopya;
  `Pull.cshtml.cs:17`, `PullNew.cshtml.cs:14`, `Settings.cshtml.cs:25-26` gereksiz alanlar.
- **B9 — Ayrıştırıcı/savunma notları:** `Markdown.cs:744-753` kalan regex'lerde
  `RegexOptions.NonBacktracking` yok (girdi `MaxSpan` ile sınırlı, sömürü bulunmadı);
  `Code/DiffHtml.cs:106-116` `IndexOf` sonucu `-1` varsayımıyla uzunluk hesaplıyor (bugün encode
  garantisiyle güvenli); `_Files.cshtml:121-124` elle kurulan tek `HtmlString` (şu an yalnızca int).
- **B10 — Tedarik zinciri:** `Containerfile:1,9,10` base imajlar digest yerine mutable tag
  (`11.0-alpine`), `apk add git` sürümü sabit değil, NuGet lock dosyası yok. CI iyi: tüm `uses:`
  tam SHA'ya pinli, `permissions: contents: read`, `persist-credentials: false`, yayın yalnızca
  `main`. Digest pinleme + `packages.lock.json` önerilir.
- **[FALSE POSITIVE]** (Kayıtta aktör olarak "Sunucu komutu" yazıyor.)
  **B11 — CLI denetim kaydı aktörsüz:** `AuditLog.cs:24` HTTP bağlamı yokken `Actor = null`;
  `admin create`/`reset-password` kayıtları sistem işleminden ayırt edilemiyor (`AdminCommands.cs`,
  `AccountService.cs:104, 130, 165`). `"cli"` gibi sentetik aktör önerilir.
- **B12 — `SecretBox` tek sabit purpose, kayıt bazlı AAD yok:** `SecretBox.cs:12`. DB yazma
  erişimi olan biri ciphertext'i kayıtlar arasında taşıyabilir; ayrıca anahtarlar veri klasöründe
  yan yana (O15'e bakın). Entity id içeren purpose önerilir.
- **[DÜZELTİLDİ]** (`1f6bbb7`: webhook adreslerini yalnızca onları değiştirebilen okuyabiliyor.)
  **B13 — Servis katmanında yetki çağırana bağlı:** `WebhookService.ListAsync(int repoId)` aktör
  almıyor (düz URL + şifreli secret döner); `WaitingService.ListAsync` repo id'lerine güveniyor.
  Bugünkü çağrılar doğru ama yeni bir sayfa unutursa sızıntı riski; servis içinde kontrol edin.
- **B14 — Token ömrü / parola değişimi (belgeli tasarım):** README'ye göre token'lar süresiz ve
  kullanıcı kendi şifresini değiştirince korunuyor (`AccessTokenService.cs`, `AccountService.cs:109-138`,
  test `AccessTokenTests.cs`). Bilinçli; istenirse "parola değişince tüm token'ları iptal et"
  seçeneği/expiry eklenebilir.
- **B15 — Sayfa durum eşlemesi tutarsız:** `Commits.cshtml.cs:45-57` `Branches.Count > 0` iken
  `Invalid` sonucunu yutup yönlendiriyor; `Edit.cshtml.cs:67-79`, `PullNew.cshtml.cs:67-76`,
  `PullSolve.cshtml.cs:53-68` `NotFound`'u 403'e çeviriyor; `Admin/Users.cshtml.cs:45-60` invalid
  girdiyi 200 ile gösteriyor. Ortak bir sonuç→cevap yardımcısı faydalı olur.
- **B16 — Test boşlukları:** Ham `!refs/heads/...` push'u, NUL'lı capability (atomic/side-band),
  Agent token'ın `main`'den PR açması, canlı DB'nin WAL olması, restore ortası hata/bozuk DB,
  inceleyenleri temizleme (D8), kimlik öncesi rate limit, dosya izinleri için test yok.
  `progress.md` 959 testin geçtiğini not ediyor; bu incelemede koşulmadı.
- **B17 — `/health` anonim ve her istekte DB bağlantısı açıyor:** `Program.cs:174-175`; düşük risk,
  gerekirse önbellekli canlılık kontrolü/proxy throttle.
- **[FALSE POSITIVE]** (Bulgu değil, inceleme anındaki durumun notu.)
  **B18 — İnceleme anındaki WIP durumu:** Çalışma ağacında commit edilmemiş `AgentGuide` değişiklikleri
  ve untracked `Mcp/AgentGuide.cs`, `tests/.../AgentGuideTests.cs` var; `get_prompt` argümanları
  regex ile sıkı doğrulanıyor, `/mcp/SKILL.md` anonim ve `Host`'tan türetilen adresi içeriyor (D3).
  Bu dosyalar commit edilmeden önce gözden geçirilmeli.

---

## Bilinçli / belgelenmiş tasarım sınırları (bulgu sayılmayanlar)

- **Kontrollerin her yazan tarafından raporlanabilmesi:** README açıkça söylüyor; yine de O9'da
  güçlendirme önerildi.
- **Prompt injection:** README (satır ~324-326) agent'ın dosya/yorum içeriğini talimat olarak
  algılayabileceğini kabul ediyor; token'ı tek repoyla sınırlama öneriliyor. Bu bir açık değil,
  bilinen LLM riski. D28 çıktı yapısı sahteciliğini azaltmak için öneri.
- **Düz HTTP + reverse proxy:** Uygulama TLS sonlandırmıyor; README proxy zorunluluğunu yazıyor.
  D1 bu modelin sertleştirilmesi.
- **Yedeklerin hassasiyeti:** README yedeğin sunucu kadar korunmasını ve eski yedeğin geri
  yüklenmesinin iptal edilmiş token'ları canlandıracağını belgeliyor (D13/D14 önerileri buna ek).
- **Token'ların süresizliği / parola değişiminde korunması:** testle sabitlenmiş bilinçli davranış (B14).

---

## Doğrulanan güvenlik kontrolleri (sorun bulunmadı)

- **XSS / çıktı kaçışı:** Tüm `Html.Raw` kullanımları `Markdown.ToHtml`, `Highlighter`/`DiffHtml`
  veya int satır numarası üretiyor; Markdown ham HTML'i atıp kendi etiketlerini kuruyor, bağlantı
  şemaları `http(s)`/`mailto`/`#` veya repo içi yolla sınırlı (`javascript:`, `data:`, `//`
  reddediliyor); CSP `script-src 'self'` ile uyumlu, inline script/style/event handler yok;
  JS yalnızca `textContent`/`createElement`; `Raw` yanıtı `attachment` + `sandbox` CSP ile.
- **CSRF:** Tüm POST formları antiforgery token'ı taşıyor/FormTagHelper üretiyor; tek
  `[IgnoreAntiforgeryToken]` statik hata sayfasında.
- **Yetkilendirme:** Repo sayfaları `AccessService.FindAsync` üzerinden; settings `RepoLevel.Full`;
  `/Admin` politika ile korunuyor; tüm mutasyon servisleri aktörü kendisi doğruluyor; oturum
  `SecurityStamp` ile her istekte DB'den doğrulanıyor; `ReturnUrl` `IsLocalUrl` ile sınırlı.
- **Git argüman/komut güvenliği:** `ProcessStartInfo.ArgumentList`, izole git config env
  (`GIT_CONFIG_GLOBAL=NUL`, `NOSYSTEM`, `NO_REPLACE_OBJECTS`), `--literal-pathspecs` + `--`,
  SHA'lar 40/64 hex, branch/tag adları listelerden seçiliyor, path bileşenlerinde `.`/`..`/boş
  reddi, repolar sayısal id ile saklanıyor.
- **SSRF guard (modern git varsayımıyla):** yalnızca http/https, userinfo/control karakter reddi,
  IPv4-mapped IPv6/özel aralıklar/legacy IP biçimleri engelli, `SocketsHttpHandler` redirect/proxy/
  cookie kapalı, `ConnectCallback` çözülen IP'yi doğruluyor; git tarafında `curloptResolve` DNS
  pinning, `followRedirects=false`, `GIT_ALLOW_PROTOCOL`, token ortamda (argv'de değil).
- **Erişim token'ları / parolalar:** 238-bit CSPRNG token, DB'de SHA-256 hash, benzersiz indeks,
  aktif kullanıcıya bağlı, repo kapsamı kontrolü, iptal anında etkili; PBKDF2 + decoy hash ile
  zamanlama eşitleme; son admin koruması; reset'te token silme.
- **Yedek çıkarma:** Whitelist'li entry adları, `Path.GetFileName` düzleştirme, yalnızca regular
  file, `CreateNew` ile duplicate ret, gzip ISIZE/CRC, DB integrity/migration doğrulaması, 0600
  nihai dosya.
- **Mirror güvenliği:** Her ref için `--force-with-lease`; hedefteki yabancı commit'lerin üzerine
  yazılmıyor; hidden mirror ref'leri `refs/justgitnet` altında ve push politikasıyla korunuyor.
- **CI / container:** Non-root `app` (UID 1654), action'lar SHA pinli, minimum izinler, statik
  dosya dışında cache `private, no-cache`.

---

## Öncelikli aksiyon planı

1. **P0 — Hemen:** K1 + Y1 (push komut listesini filtrele/ref adlarını doğrula, NUL ayrıştırmasını
   düzelt, regresyon testleri). Bu ikisi birlikte yetki modelini fiilen devre dışı bırakıyor.
2. **P0 — Kısa süre içinde:** O1 (agent PR ön eki), O2 (git sürümü zorunluluğu), O3–O4
   (proxy güveni + login throttle), O9–O12 (kontrol sahteciliği ve secret tarama açıkları),
   O13 (Windows case bypass).
3. **P1:** O5–O8 (DoS/kuyruk/merge yarışları), O14–O16 (git HTTP sınırı, izinler, WAL),
   D8 (500 hatası), D5 (token adı), D11–D12 (yedek/restore sağlamlığı), D3 (Host/PublicUrl).
4. **P2:** Kalan düşük maddeler, B grubu kod kalitesi ve test boşlukları (B16), tedarik zinciri
   sertleştirmesi (B10).
