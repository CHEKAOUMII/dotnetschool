# تقرير مراجعة الأمان: التطبيق (WPF) ↔ الخادم المركزي ↔ PostgreSQL ↔ Docker

- **تاريخ المراجعة:** 2026-12-10
- **النطاق:**
  1. عميل سطح المكتب (`Pencil2.App` و`Pencil2.Contracts`)
  2. الخادم المركزي (`Pencil2.Server` و`Pencil2.Application` و`Pencil2.Infrastructure`)
  3. قاعدة البيانات الحية (`PostgreSQL 19` داخل Docker)
  4. الخادم المضيف وجدار الحماية وDocker وCaddy وخط النسخ الاحتياطي (`/opt/pencil2/production`)
- **الحالة العامة:** الأساس الأمني للمنظومة **جيد جدًا** (WireGuard فقط للإنتاج، PostgreSQL معزول وبأقل صلاحيات، جلسات 256-bit مخزّنة كـ SHA-256، تجزئة PBKDF2-SHA256 بـ 600 ألف دورة، ولا توجد ثغرات SQL Injection). تُبرز هذه المراجعة الثغرات والتقويات العملية المتبقية مرتّبة حسب الأولوية.

---

## ملخص النتائج حسب الخطورة

| # | الخطورة | الطبقة | العنوان |
|---|---|---|---|
| 1 | حرج (Critical) | المضيف / Docker | تجاوز Docker لجدار الحماية ومنافذ مكشوفة لخدمات جانبية على نفس الخادم |
| 2 | حرج (Critical) | المضيف / Docker | عضوية `ubuntu` في مجموعة `docker` (صلاحية تعادل `root`) |
| 3 | حرج (Critical) | الخادم / التطبيق | ثغرة صلاحيات عبر الأسلاك (Cross-Cycle IDOR) في حضور الموظفين |
| 4 | مرتفع (High) | PostgreSQL / النسخ | النسخ الاحتياطي غير مجدول والمزامنة الخارجية معطّلة (`MOROCCO_SYNC_MODE=none`) |
| 5 | مرتفع (High) | Docker / Caddy | غياب تشديد الحاويات وحدود الموارد وتثبيت الصور بالـ digest وتعطيل واجهة إدارة Caddy |
| 6 | مرتفع (High) | الخادم / المصادقة | غياب Rate Limiting وعدم تفعيل `UseForwardedHeaders` على مسارات تسجيل الدخول |
| 7 | مرتفع (High) | عميل WPF | رابط الخادم قابل للتعديل بلا تثبيت شهادة (Pinning) وبناء غير موقّع رقميًا |
| 8 | متوسط (Medium) | PostgreSQL | تشديد إضافي لقاعدة البيانات (`PUBLIC`، حد الاتصالات، `trust` محليًا، TLS داخلي، `FOR ROLE`) |
| 9 | متوسط (Medium) | الخادم / الجلسات | فجوات دفاعية في `ServerContextMiddleware` وتغيير كلمة المرور ومفتاح التوقيع المؤقت |
| 10 | متوسط (Medium) | عميل WPF / Caddy | غياب قفل الخمول، صلاحيات `%LOCALAPPDATA%\Pencil2`، وحد `50MB` عام في Caddy |
| 11 | منخفض (Low) | العميل / الخادم | تسرب مسارات محتملة في السجلات، ملفات `.pdb`/`Dockerfile` داخل `/app`، ومعلومات `/healthz` |

---

## 1. النتائج الحرجة (Critical)

### C1. تجاوز Docker لجدار الحماية ومنافذ مكشوفة لخدمات جانبية على نفس الخادم
- **الأدلة المباشرة على الخادم والمرجع:**
  - [deploy/postgresql/README.md](../../deploy/postgresql/README.md) (سطر 30) يوثّق أن Docker يتجاوز قواعد الجدار الناري العادية.
  - على الخادم الحي: سلسلة `iptables INPUT` ترفض غير المصرح به (تسمح فقط بـ `22` و`51820/udp` و`8317/tcp`)، لكن `FORWARD` يمر عبر `DOCKER-USER` (**فارغة تمامًا**) ثم `DOCKER` الذي يقبل تلقائيًا 6 منافذ منشورة على `0.0.0.0` لحاوية غير مرتبطة بالإنتاج (`cli-proxy-api`: `1455, 8085, 8317, 11451, 51121, 54545`).
  - يستمع `rpcbind` على `0.0.0.0:111` و`t3` على `0.0.0.0:3773`، وتعمل بيئة `staging` وحاويات الاختبار (`pencil2-wpf-acceptance` و`pencil2-wpf-demo`) وقاعدة PostgreSQL محلية أخرى على نفس الخادم مع الإنتاج.
- **الأثر:** اختراق أي خدمة جانبية أو حاوية اختبار على المضيف يمنح المهاجم موطئ قدم مباشر على خادم الإنتاج وبيانات المؤسسة.
- **الإصلاح الموصى به:**
  1. فصل `cli-proxy-api` وبيئة `staging`/الاختبار عن خادم الإنتاج، أو ربط جميع خدماتها بـ `127.0.0.1` أو واجهة WireGuard فقط.
  2. إيقاف وتعطيل `rpcbind` إن لم تكن هناك حاجة لـ NFS.
  3. تقييد OCI Security List على `UDP 51820` و`TCP 22` فقط (ومن عناوين IP إدارية محددة إن أمكن).
  4. تثبيت قواعد دائمة في `DOCKER-USER`:
     ```bash
     iptables -I DOCKER-USER 1 -m conntrack --ctstate ESTABLISHED,RELATED -j ACCEPT
     iptables -I DOCKER-USER 2 -i wg-pencil2 -p tcp --dport 443 -j ACCEPT
     iptables -I DOCKER-USER 3 -i enp0s6 -j DROP
     ```

### C2. عضوية المستخدم `ubuntu` في مجموعة `docker` (صلاحية تعادل `root`)
- **الأدلة:**
  - [deploy/postgresql/README.md](../../deploy/postgresql/README.md) (سطر 50).
  - على الخادم الحي: `docker:x:987:ubuntu`، و`/var/run/docker.sock` مملوك لـ `root:docker` (`0660`)، ويملك `ubuntu` ملف `/opt/pencil2/production/.env` ومجلد `/var/backups/pencil2` وسكربت الفحص `/home/ubuntu/pencil2-pq.sh`.
- **الأثر:** أي اختراق لحساب `ubuntu` يسمح بتركيب نظام الملفات الجذري `/` داخل حاوية مميزة وقراءة جميع أسرار `.env` وحجوم PostgreSQL والسيطرة الكاملة على المضيف.
- **الإصلاح الموصى به:** إزالة `ubuntu` من مجموعة `docker` واستخدام `sudo` مقيدًا بقائمة أوامر نشر محددة (أو الانتقال إلى Rootless Docker)، وحذف `/home/ubuntu/pencil2-pq.sh` بعد انتهاء الصيانة.

### C3. ثغرة صلاحيات عبر الأسلاك (Cross-Cycle IDOR) في حضور الموظفين
- **الأدلة:**
  - [StaffAttendanceService.cs](../../dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs) (أسطر 134–209 لـ `UpdateAsync` وأسطر 212–238 لـ `DeleteAsync`).
  - [EfStaffAttendanceRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStaffAttendanceRepository.cs) (أسطر 31–37 لـ `FindByIdAsync` وأسطر 208–223 لـ `DeleteAsync`).
  - [StaffAttendanceAndTeachersEndpoints.cs](../../dotnet/src/Pencil2.Server/Endpoints/StaffAttendanceAndTeachersEndpoints.cs) (أسطر 182–199).
- **الأثر:**
  - في `DeleteAsync(int id)`: يتحقق الكود من `existing.SchoolYear != year` فقط، ولا يتحقق إطلاقًا من أن `existing.TeacherId` ينتمي إلى السلك النشط للمستخدم (`cycle`) قبل استدعاء `_repo.DeleteAsync(id)`.
  - في `UpdateAsync`: يتحقق من الدروس (`RequireTeacherLessonsAsync`) للأستاذ الجديد في الطلب `request.TeacherId` فقط، لا للأستاذ صاحب السجل الأصلي `existing.TeacherId`.
  - بالتالي يمكن لمستخدم يملك صلاحية `StaffWrite` ومحصور في سلك واحد أن يعدّل أو يحذف سجل غياب أستاذ في سلك آخر عبر تمرير رقم `id`.
- **الإصلاح الموصى به:** التحقق من أن `existing.TeacherId` مرتبط بالسلك النشط `cycle` والسنة `year` (بالمثل كما في `RequireWritableTeacherAsync` بملف `StaffAttendanceAndTeachersEndpoints.cs`) قبل التعديل أو الحذف، وإضافة اختبارات تفويض سلبية عبر الأسلاك.

---

## 2. النتائج المرتفعة (High)

### H1. النسخ الاحتياطي غير مجدول ومحلي فقط (`MOROCCO_SYNC_MODE=none`)
- **الأدلة:**
  - [deploy/postgresql/scripts/backup.sh](../../deploy/postgresql/scripts/backup.sh) (سطر 69 وسطر 131).
  - [deploy/postgresql/.env.example](../../deploy/postgresql/.env.example) (سطر 59).
  - على الخادم الحي: لا يوجد أي `crontab` (لـ `ubuntu` أو `root`) ولا `/etc/cron.d` ولا `systemd timer` يشغّل `backup.sh`. آخر نسختين كانتا يدويتين في `2026-12-09` فقط داخل `/var/backups/pencil2`، ومضبوط في `.env`: `MOROCCO_SYNC_MODE=none`.
- **الأثر:** أي عطل في القرص أو الخادم يؤدي إلى فقدان كامل للبيانات المسجّلة بعد آخر نسخة يدوية.
- **الإصلاح الموصى به:**
  1. إنشاء `systemd service + timer` يومي لتشغيل `/opt/pencil2/production/scripts/backup.sh`.
  2. تفعيل `MOROCCO_SYNC_MODE=oci` (منطقة `af-casablanca-1`) أو `lan_mirror`، وتعديل `backup.sh` ليفشل صراحة في الإنتاج إذا كان `MOROCCO_SYNC_MODE=none` أو فشلت المزامنة.
  3. تشديد [verify-restore.sh](../../deploy/postgresql/scripts/verify-restore.sh) (أسطر 96 و128) بحيث يلزم وجود ملف `.sha256` في الإنتاج ويتحقق من أعداد الصفوف في الجداول الأساسية بدل `SELECT 1` فقط، وإبقاء `AGE_IDENTITY_FILE` خارج ملف `.env` الإنتاجي.

### H2. غياب تشديد حاويات Docker وتثبيت الصور وتعطيل واجهة إدارة Caddy
- **الأدلة:**
  - [deploy/postgresql/docker-compose.yml](../../deploy/postgresql/docker-compose.yml) (أسطر 12، 55، 64، 85).
  - [deploy/postgresql/Dockerfile.server-runtime](../../deploy/postgresql/Dockerfile.server-runtime) (سطر 3).
  - [deploy/postgresql/Caddyfile](../../deploy/postgresql/Caddyfile) (سطر 6).
- **الأثر:**
  - جميع الحاويات تعمل بلا حدود ذاكرة/معالج/PIDs (`mem=0`) وبلا `cap_drop: ["ALL"]` أو `no-new-privileges:true` أو `read_only: true`.
  - استخدام وسوم صور متغيّرة (`postgres:19.0-alpine`، `caddy:2-alpine`، `mcr.microsoft.com/dotnet/aspnet:10.0`، `pencil2-server:latest`) يسمح بتغيّر محتوى الصورة دون مراجعة.
  - واجهة إدارة Caddy غير معطّلة صراحة (`admin off`)، ولا يوجد `healthcheck` لـ `pencil2-server` أو `caddy`.
- **الإصلاح الموصى به:**
  1. إضافة `admin off` داخل الكتلة العامة في `Caddyfile`:
     ```caddy
     {
         admin off
         default_sni {$PENCIL2_DOMAIN}
     }
     ```
  2. إضافة تشديد وحدود موارد لكل حاوية في `docker-compose.yml` (مع تعديل المسارات القابلة للكتابة لـ PostgreSQL وCaddy):
     ```yaml
     security_opt: ["no-new-privileges:true"]
     cap_drop: ["ALL"]
     read_only: true
     tmpfs: ["/tmp"]
     deploy:
       resources:
         limits:
           memory: 512M
           cpus: "1.0"
           pids: 256
     ```
  3. تثبيت الصور بـ `@sha256:...` وإضافة `healthcheck` لـ `pencil2-server` (`/readyz`) و`caddy`.

### H3. غياب تحديد معدل الطلبات (Rate Limiting) و`UseForwardedHeaders` على مسارات المصادقة
- **الأدلة:**
  - [Program.cs](../../dotnet/src/Pencil2.Server/Program.cs) (لا يوجد `AddRateLimiter` ولا `UseForwardedHeaders`).
  - [LockoutPolicy.cs](../../dotnet/src/Pencil2.Application/Auth/LockoutPolicy.cs) (أسطر 9–11: قفل بعد 5 محاولات بجدول `5s, 15s, 30s, 60s, 120s` لكل مستخدم).
  - [PasswordHasher.cs](../../dotnet/src/Pencil2.Infrastructure/Auth/PasswordHasher.cs) (سطر 19: `600_000` دورة PBKDF2-SHA256).
- **الأثر:** يمكن استنزاف معالج الخادم (CPU DoS) بإرسال طلبات متزامنة إلى `/api/v1/auth/login` أو `/api/v1/auth/change-password`، كما يمكن تنفيذ رش لكلمات المرور (Password Spraying) عبر حسابات مختلفة؛ ونظرًا لغياب `UseForwardedHeaders`، لا يرى Kestrel عنوان العميل الحقيقي الممرّر من Caddy (`X-Real-IP`/`X-Forwarded-For`).
- **الإصلاح الموصى به:** تفعيل `UseForwardedHeaders` مع قصر `KnownNetworks` على شبكة `pencil2_edge` فقط، وتطبيق `AddRateLimiter` لكل عنوان IP على `/api/v1/auth/login` و`/api/v1/auth/change-password`، وتصعيد مدة القفل بعد المحاولات المتكررة.

### H4. عميل WPF: رابط الخادم قابل للتعديل بلا تثبيت شهادة وبناء غير موقّع رقميًا
- **الأدلة:**
  - [ServerPilotOptions.cs](../../dotnet/src/Pencil2.App/Services/ServerPilotOptions.cs) (سطر 56)، [LoginViewModel.cs](../../dotnet/src/Pencil2.App/Startup/LoginViewModel.cs) (سطر 190)، [PilotSessionState.cs](../../dotnet/src/Pencil2.App/Services/Pilot/PilotSessionState.cs) (سطر 380).
  - [package-win-x64.ps1](../../dotnet/package-win-x64.ps1) (سطر 21)، [Pencil2.App.csproj](../../dotnet/src/Pencil2.App/Pencil2.App.csproj) (سطر 9).
- **الأثر:**
  - يقبل العميل أي رابط `https://` يحمل شهادة موثوقة في مخزن Windows دون قائمة عناوين مسموحة أو تثبيت لبصمة شهادة Caddy (`SPKI/CA pinning`)، ما يفتح مجالًا لتحويل الدخول إلى خادم مزوّر عبر تعديل `pilot-login.json` أو حقل الرابط.
  - الملف التنفيذي `Pencil2.App.exe` غير موقّع بـ Authenticode ويُوزّع يدويًا بلا قناة تحديث موثّقة بالتوقيع والتجزئة.
- **الإصلاح الموصى به:** تقييد رابط الخادم بقائمة عناوين مسموحة مع تثبيت بصمة شهادة Caddy في إصدار الإنتاج، وتوقيع حزمة Windows رقميًا وتوزيع التحديثات عبر MSIX أو Velopack فوق HTTPS مع التحقق من التوقيع/الهاش.

---

## 3. النتائج المتوسطة (Medium)

### M1. تشديد إضافي لإعدادات وصلاحيات PostgreSQL
- **الأدلة المباشرة على الخادم + الملفات:**
  - [deploy/postgresql/initdb/01-create-app-role.sh](../../deploy/postgresql/initdb/01-create-app-role.sh) (سطر 36).
  - [DatabaseProvider.cs](../../dotnet/src/Pencil2.Infrastructure/Data/DatabaseProvider.cs) (أسطر 36–82).
  - على القاعدة الحية:
    - `ssl = off` بين `pencil2-server` و`pencil2-postgres` (مخفّف حاليًا بشبكة `pencil2_internal` على نفس المضيف، لكنه يصبح خطرًا مرتفعًا إذا فُصل الخادمان مستقبلًا).
    - `pg_hba.conf` يعتمد `trust` على `local` و`127.0.0.1/32` داخل الحاوية (السلوك الافتراضي لصورة Postgres؛ يسمح بدخول `superuser` بلا كلمة مرور عبر `docker exec`).
    - `rolconnlimit = -1` لـ `pencil2_app` (بدون حد أقصى للاتصالات مقابل `max_connections = 100`).
    - `log_connections` و`log_disconnections` معطّلان.
    - صلاحيات `PUBLIC` على قاعدة البيانات (`CONNECT/TEMP`) وعلى مخطط `public` (`USAGE`) لم تُسحب.
    - `ALTER DEFAULT PRIVILEGES` في `01-create-app-role.sh` بدون `FOR ROLE pencil2_admin` (لن تشمل أي جداول تُنشأ مستقبلًا بدور آخر).
- **الإصلاح الموصى به:**
  ```sql
  REVOKE ALL ON DATABASE pencil2 FROM PUBLIC;
  REVOKE ALL ON SCHEMA public FROM PUBLIC;
  GRANT CONNECT ON DATABASE pencil2 TO pencil2_app;
  GRANT USAGE ON SCHEMA public TO pencil2_app;
  ALTER ROLE pencil2_app CONNECTION LIMIT 40;
  ALTER DEFAULT PRIVILEGES FOR ROLE pencil2_admin IN SCHEMA public
      GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO pencil2_app;
  ALTER DEFAULT PRIVILEGES FOR ROLE pencil2_admin IN SCHEMA public
      GRANT USAGE, SELECT ON SEQUENCES TO pencil2_app;
  ```
  وتفعيل `log_connections=on` و`log_disconnections=on` في إعدادات Postgres، والنظر في تفعيل TLS الداخلي عند الحاجة.

### M2. فجوات دفاعية في الوسيط (`ServerContextMiddleware`) ودورة الجلسات
- **الأدلة:**
  - [ServerContextMiddleware.cs](../../dotnet/src/Pencil2.Server/Security/ServerContextMiddleware.cs) (أسطر 50 و171).
  - [AuthEndpoints.cs](../../dotnet/src/Pencil2.Server/Endpoints/AuthEndpoints.cs) (أسطر 136–153).
  - [ServerOptions.cs](../../dotnet/src/Pencil2.Server/Security/ServerOptions.cs) (أسطر 27 و46).
- **الملاحظات:**
  - شرط `MinClientVersion` لا يُطبّق إلا إذا أرسل العميل ترويسة `X-App-Version`؛ حذفها يتجاوز الفحص.
  - `RefreshLiveAuthorizationAsync` يتحقق من `user.Disabled` على كل طلب ولا يتحقق من `user.MustChangePassword` (إعادة التعيين الإدارية عبر API تلغي الجلسات، لكن التحقق في الوسيط يضيف طبقة حماية إذا عُدّل الحقل مباشرة).
  - `ChangePasswordAsync` لا يستدعي `sessionStore.RevokeAllForUserAsync(user.Id)` قبل إصدار الجلسة الجديدة.
  - `Server__CorrectionSigningKey` غير مضبوط في `.env` الإنتاجي، فيُنشأ مفتاح مؤقت في الذاكرة يتغيّر مع كل إعادة تشغيل.
- **الإصلاح الموصى به:** إلزام `X-App-Version` على المسارات غير المستثناة، فحص `user.MustChangePassword` في `RefreshLiveAuthorizationAsync`، استدعاء `RevokeAllForUserAsync` عند تغيير كلمة المرور، وضبط `Server__CorrectionSigningKey` (32 بايت عشوائيًا) في `.env`.

### M3. قفل الخمول وصلاحيات الملفات المحلية في عميل WPF وحد الحجم العام في Caddy
- **الأدلة:**
  - [PilotSessionState.cs](../../dotnet/src/Pencil2.App/Services/Pilot/PilotSessionState.cs) (أسطر 165، 176، 435).
  - [AppHostFactory.cs](../../dotnet/src/Pencil2.App/Services/AppHostFactory.cs) (أسطر 51، 60، 94) و[RememberedPilotLogin.cs](../../dotnet/src/Pencil2.App/Startup/RememberedPilotLogin.cs) (سطر 61).
  - [deploy/postgresql/Caddyfile](../../deploy/postgresql/Caddyfile) (سطر 32).
- **الملاحظات:**
  - العميل يحفظ `ExpiresAtUtc` لكنه لا يفرض مؤقت انتهاء أو قفل خمول استباقي، كما لا يرفض استجابة `200 OK` إذا حملت `MustChangePassword = true`.
  - مجلد `%LOCALAPPDATA%\Pencil2` يرث صلاحيات ACL الافتراضية، ما يعرّض `pilot-login.json` وملفات المعاينة والتسجيل لمستخدمين آخرين على حساب Windows مشترك.
  - خيارات `AllowInsecureLoopbackHttp` و`Encryption:Enabled=false` قابلة للتمرير عبر متغيرات البيئة أو سطر الأوامر في غير وضع الإنتاج المقفل.
  - في `Caddyfile`: حد `request_body { max_size 50MB }` عام على جميع المسارات بدل حصره في `/api/v1/imports/stage` (وتحديد حد أصغر كـ `2MB` لباقي المسارات).
- **الإصلاح الموصى به:** إضافة مؤقت خمول وانتهاء جلسة في العميل، تطبيق ACL مقيّد بالمستخدم الحالي فقط على `%LOCALAPPDATA%\Pencil2`، تعطيل خيارات التخفيض الأمني في إصدارات Release، وتخصيص حد `50MB` في Caddy لمسار الرفع فقط.

### M4. تقليل نطاق تعرض بيئة `staging` والحاويات الاختبارية
- **الأدلة:** [deploy/postgresql/docker-compose.staging.yml](../../deploy/postgresql/docker-compose.staging.yml) (سطر 36) والملاحظة الحية للحاويات `pencil2-staging-server` (`127.0.0.1:18080`) و`pencil2-wpf-acceptance` (`127.0.0.1:18082`) و`pencil2-wpf-demo` (`127.0.0.1:18081`).
- **الإصلاح الموصى به:** إيقاف وإزالة حاويات القبول والتجربة غير المستخدمة، ونقل `staging` إلى خادم منفصل كلما أمكن.

---

## 4. النتائج المنخفضة (Low)

- **سجلات الأخطاء وكلمة المرور في العميل:** قد تتضمن ملفات السجل (`logs\pencil2-.log`، احتفاظ 14 يومًا) أسماء ملفات أو بيانات ضمن رسائل الاستثناءات ([AppLogging.cs](../../dotnet/src/Pencil2.App/Services/AppLogging.cs)، سطر 15)، كما أن `PasswordBox` يُفرّغ عند الفشل فقط ([LoginWindow.xaml.cs](../../dotnet/src/Pencil2.App/Startup/LoginWindow.xaml.cs)، سطر 98). يُنصح بتفريغه مباشرة بعد القراءة وتنقيح الرسائل قبل التسجيل.
- **ملفات زائدة داخل صورة الخادم:** مجلد `/app` في حاوية الإنتاج يضم `Dockerfile` وملفات رموز التصحيح `.pdb`؛ أضف `.dockerignore` و`-p:DebugType=None` عند النشر.
- **مسارا `/healthz` و`/readyz`:** متاحان بلا مصادقة ويكشفان نوع مزوّد قاعدة البيانات و`ConfigVersion` ([HealthEndpoints.cs](../../dotnet/src/Pencil2.Server/Endpoints/HealthEndpoints.cs)، أسطر 23–24)؛ أثرهما محدود داخل WireGuard لكن يفضّل تقليص محتوى الاستجابة العامة.

---

## 5. نقاط القوة التي تم التحقق منها

- **الشبكة والوصول:**
  - `pencil2-proxy` (Caddy) الإنتاجي مقيد بعنوان WireGuard (`10.254.21.1:443`) فقط.
  - `pencil2-postgres` لا ينشر أي منفذ على المضيف ومربوط فقط بشبكة `pencil2_internal` (`internal: true`) التي لا يصل إليها Caddy.
  - SSH مقفل بالمفاتيح فقط (`PasswordAuthentication no`، `KbdInteractiveAuthentication no`، `PermitRootLogin prohibit-password`).
- **قاعدة البيانات:**
  - الدور التطبيقي `pencil2_app` محصور بمبدأ أقل صلاحية (`NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT`)، يملك فقط `SELECT, INSERT, UPDATE, DELETE` على الجداول الـ 69 و`USAGE, SELECT` على التسلسلات، بلا `CREATE` ولا `TRUNCATE`.
  - كلمات مرور الأدوار تستخدم `scram-sha-256`، وجميع استعلامات التطبيق معلمات (لم تُرصد ثغرات SQL Injection).
  - النسخ الاحتياطي في `backup.sh` يبث `pg_dump -Fc` مباشرة إلى تشفير `age` دون كتابة نسخة نصية على القرص، بصلاحيات `0700`/`0600` وملف تحقق `.sha256`.
- **المصادقة والجلسات والرفع:**
  - الرفض الافتراضي في `ServerContextMiddleware` (4 مسارات فقط مستثناة: `/healthz`، `/readyz`، `/api/v1/auth/login`، `/api/v1/auth/change-password`).
  - تجزئة كلمات المرور بـ PBKDF2-SHA256 (`600,000` دورة) مع Dummy Hash لتوحيد زمن الاستجابة ومنع تعداد الحسابات، وعدّاد محاولات ذري في `login_attempts`.
  - رموز جلسة 256-bit عشوائية تُحفظ كـ SHA-256 فقط في `server_sessions` مع مقارنة ثابتة الزمن (`FixedTimeEquals`)، ومدة مطلقة 12 ساعة ومهلة خمول 60 دقيقة، وإلغاء فوري بالـ `generation`، وتحديث حي لصلاحيات الدور والأسلاك على كل طلب.
  - التحقق من الصلاحيات داخل `IdempotencyEndpointFilter` قبل إعادة أي استجابة مخزنة.
  - التحقق من نطاق السلك والسنة في نقاط نهاية الأساتذة والملف الكامل للتلميذ، وتأمين الرفع المرحلي في `FileSystemStagedUploadStore` بأسماء UUID وصلاحيات `0600` وحدود حجم وحصة تخزين.
  - `ApiExceptionHandler` لا يسرّب تفاصيل `StackTrace` للعميل.
- **عميل WPF:**
  - لا يوجد أي التفاف على التحقق من شهادات TLS (`DangerousAcceptAnyServerCertificateValidator` غير موجود)، و`AllowAutoRedirect=false` و`UseCookies=false`.
  - رمز الجلسة محفوظ في الذاكرة فقط ولا يُكتب للقرص، ويُمسح عند تسجيل الخروج أو خطأ `401`.
  - وضع الـ pilot يُغلق SQLite المحلي، والوضع التقليدي يشفّره بـ SQLCipher مع مفاتيح محمية بـ DPAPI.

---

## 6. خطة عمل مقترحة حسب الأولوية

- [ ] **فوري (خلال 24 ساعة):**
  - [ ] إصلاح ثغرة Cross-Cycle IDOR في `StaffAttendanceService.UpdateAsync` و`DeleteAsync` مع اختبارات تفويض سلبية.
  - [ ] جدولة `backup.sh` يوميًا عبر `systemd timer` وتفعيل `MOROCCO_SYNC_MODE` خارج الخادم.
  - [ ] تأمين `DOCKER-USER` وتقييد OCI Security List وإزالة/فصل المنافذ العامة لـ `cli-proxy-api` وتعطيل `rpcbind` وحذف `/home/ubuntu/pencil2-pq.sh`.
- [ ] **قصير المدى (هذا الأسبوع):**
  - [ ] إضافة `UseForwardedHeaders` و`AddRateLimiter` على `/api/v1/auth/login` و`/change-password`.
  - [ ] تشديد `ServerContextMiddleware` (`MustChangePassword` وإلزام `X-App-Version`)، واستدعاء `RevokeAllForUserAsync` عند تغيير كلمة المرور، وضبط `Server__CorrectionSigningKey`.
  - [ ] تنفيذ أوامر سحب صلاحيات `PUBLIC` وتحديد `CONNECTION LIMIT` وتفعيل `log_connections` في PostgreSQL.
  - [ ] إضافة `admin off` وحدود الحجم المخصّصة في `Caddyfile`، وتشديد `docker-compose.yml` (`cap_drop`, `no-new-privileges`, `read_only`, حدود الموارد، `healthcheck`، وتثبيت الصور بالـ digest).
- [ ] **متوسط المدى:**
  - [ ] إزالة `ubuntu` من مجموعة `docker` (أو الانتقال إلى Rootless Docker) وفصل `staging` عن خادم الإنتاج.
  - [ ] إضافة قائمة عناوين مسموحة + تثبيت شهادة Caddy وقفل الخمول وتشديد ACLs لمجلد البيانات وتوقيع حزمة Windows في عميل WPF.
