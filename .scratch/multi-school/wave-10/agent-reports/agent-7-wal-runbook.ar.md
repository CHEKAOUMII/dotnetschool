# الموجة 10 — الوكيل 7 (المسار 7): تحويل تجربة WAL إلى runbook تشغيلي مجرّب واختبار فعلي محلي

**14 ديسمبر 2026 · فرع `feature/multi-school-wave-2` · مختبر PostgreSQL 19.0 مؤقت جديد خاص بهذا المسار على loopback (127.0.0.1) بمصادقة SCRAM-SHA-256 وبيانات اصطناعية فقط · `simulationOnly=true` · `acceptedForOperations=false` · لا اعتماد لأي قرار من D01–D08، ولا حكم على أهداف D03، ولا فتح للدفعة 13. لم يُمسّ `appsettings.json` ولم يتغير وضع التشغيل اليومي، ولم يحدث أي اتصال إنتاج أو نشر أو كتابة git.**

## الخلاصة

حُوّلت تجربة استرجاع WAL الفيزيائي في الموجة 9 إلى دليل تشغيل عربي مجرّب (`deploy/postgresql/recovery-runbook.ar.md`) وسكربت PITR محمي (`deploy/postgresql/scripts/pitr-restore.ps1`): لا يعمل افتراضياً، يشترط تأكيدات مكتوبة صريحة وجذر عمليات مضبوطاً وloopback فقط، يتحقق من هوية العنقود (`system_identifier`) ونسخة الثنائيات 19 وسلامة النسخة (`pg_verifybackup`) وسلسلة WAL قبل أي استرجاع، ولا يوقف أو يحذف إلا موارد أنشأها بعد تحقق pid/المسار والملكية. مُدّد اختبار التجربة الفيزيائية الكاملة (`Wave9WalRecoveryExperimentTests`) بأشجار ملفات اصطناعية للسجل والمدرستين (ملف قبل الهدف حاضر بعدده وبصمته، ملف بعد الهدف غائب) ومدد منفصلة لكل مرحلة، وأُضيفت اختبارات عقد Wave10 (`Wave10WalRecoveryRunbookTests`) بحراس رفض فعلية عبر استدعاء السكربت نفسه.

التمرين الحي للسكربت المحمي (Init → BaseBackup → Exercise SchoolB → Exercise Registry → EvaluateReport → Cleanup) نجح كاملاً في محاولته الأولى على مختبر جديد (التفاصيل في §الاختبارات). اختبار المخطط الكامل عبر HTTP نجح **1/1 منفرداً مرتين**: محاولة أولى ببناء موثّق سابق أثناء عطل ملف مشترك متوازٍ (`backupMs=41858`، `restoreUntilReadyMs=14543`، `pgVerifyBackupMs=1179`، `invalidateMs=1400`، `filesVerifyMs=17`)، ومحاولة ثانية على الكود النهائي ببناء كامل (`backupMs=43826`، `restoreStartMs=12237`، `restoreUntilReadyMs=14488`، `pgVerifyBackupMs=1239`، `invalidateMs=1417`، `filesVerifyMs=15`)، ببصمات ملفات متطابقة في المحاولتين. اختبارات Wave10 ‏14/14، والمجموعة النهائية مع المجاورة الثابتة 26/26 على البناء الكامل الحالي.

## النطاق والملكية

نطاقي حصراً كما كُلّفت: `deploy/postgresql/scripts/pitr-restore.ps1`، سكربت تجربة WAL للموجة 9 (`.scratch/multi-school/wave-9/recovery-experiment/run-wal-recovery-experiment.ps1`)، `deploy/postgresql/recovery-runbook.ar.md` (جديد)، `Wave9WalRecoveryExperimentTests.cs` (تمديد)، `Wave10WalRecoveryRunbookTests.cs` (جديد)، وهذا التقرير. لم ألمس أي ملف مشترك للمنسّق (`Program.cs`، `TenantHosting.cs`، `SyntheticSchoolHost.cs`، `TenantAuthentication.cs`، `RegistrySchema.cs`، أي `appsettings.json`، `.github/workflows/dotnet.yml`) ولا ملفات الوكلاء المتوازين السبعة.

## الملفات المعدّلة/الجديدة

| الملف | النوع | ما تغيّر فيه |
|---|---|---|
| `deploy/postgresql/scripts/pitr-restore.ps1` | معدّل | الوضع الافتراضي `None` (خروج 2 بلا أي عمل)؛ تأكيدان مكتوبان `-ConfirmSyntheticLab`/`-ConfirmDestructiveCleanup` قبل أي أداة؛ `-OpsRoot` (افتراضي `%TEMP%`) يحكم `-LabRoot` ومسارات الإخراج؛ `-LabHost` loopback فقط؛ تثبيت `clusterSystemIdentifier` عند التهيئة ومطابقته عند النسخ/الاسترجاع وبعده؛ `pg_verifybackup` مقاس بعد كل نسخة أساسية وقبل كل استرجاع مع رفض عند الفشل؛ سلسلة WAL تُرفض قبل بدء الاسترجاع لا بعده؛ `phaseDurationsMs` في التقرير (`pgVerifyBackupPreRestoreMs`, `restoreStartMs`→`restoreUntilReadyMs`, `postRestoreVerifyMs`)؛ إيقاف/حذف مقيدان بتحقق `postmaster.pid` (pid + مسار بيانات + عملية `postgres`) وعلامة/ملكية المختبر؛ إصلاح `Fail-Usage` ليخرج بـ2 فعلاً (كان `Write-Error` يتحول لخطأ قاتل يخرج بـ1 تحت `ErrorActionPreference=Stop`) |
| `deploy/postgresql/recovery-runbook.ar.md` | جديد | دليل عربي مجرّب خطوة بخطوة: حراس السلامة، تمرين السكربت (مسبار)، تمرين المخطط الكامل عبر HTTP، استخراج مدرسة واحدة، إبطال الجلسات الآلي وفجواته، التخزين داخل المغرب والتدوير المقترح، جدول مقارنة المقاس بالمقترحات D03 (فرق حسابي فقط)، فجوات D03 الصريحة، التنظيف |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave9WalRecoveryExperimentTests.cs` | ممدد | أشجار ملفات اصطناعية (`files-registry`, `files-school-b`, `files-school-a`) بملفات قبل الهدف ببصمات SHA-256 مسجلة، لقطات عند الهدف وبيانات عدد/بصمة، ملفات بعد الهدف؛ بعد الترقية: استبدال شجرتي السجل وب بلقطتيهما وإثبات الحضور بعدد وبصمة والغياب لملفي بعد الهدف، وشجرة أ الحية على المصدر بلا مساس؛ مدد جديدة `restoreUntilReadyMs` (بدء حتى ترقية) و`pgVerifyBackupMs` و`invalidateMs` (رفع الجيل حتى 401) و`filesVerifyMs`؛ إثبات وجهتي السجل المسترجَع؛ قبول متغيري `PENCIL2_WAVE10_*` قبل `WAVE9_*` |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10WalRecoveryRunbookTests.cs` | جديد | 4 حالات رفض فعلية باستدعاء السكربت عبر pwsh (افتراضي بلا عمل، غياب التأكيد، host غير loopback، LabRoot خارج الجذر — كلها خروج 2 وعدم إنشاء المجلد)؛ تثبيتات ثابتة للحراس وعدم ادعاء القبول؛ تثبيت أقسام الدليل العربي؛ تثبيت مدد/ملفات الاختبار الممدد والمشغّل؛ حساب فرق نقي عن مقترحات D03 مع `AcceptedForOperations=false` دائماً واستبعاد مرحلة النسخ من مجموع الاسترجاع |
| `.scratch/multi-school/wave-9/recovery-experiment/run-wal-recovery-experiment.ps1` | معدّل بأدنى حد | وسيط `-LabPrefix` (افتراضيه `pencil2-wave9-wal-lab-` يبقي هوية الموجة 9 حرفياً) واسم علامة مشتق منه؛ ضبط متغيري `PENCIL2_WAVE10_WORK_DIR`/`PENCIL2_WAVE10_ARCHIVE_DIR` بجانب WAVE9 وتنظيفهما؛ بادئة آثار محايدة؛ حقل `labPrefix` في الملخص |
| `.scratch/multi-school/wave-10/recovery-runbook-evidence/pitr-drill/` | دليل تشغيل | تقارير المسبار الحية المنسوخة قبل حذف المختبر: تقريرا SchoolB/Registry + فحصا WAL + `eval-schoolb.json` + `lab-info.json` + `backup-info.json` |
| `.scratch/multi-school/wave-10/recovery-runbook-evidence/attempt-1/` و`attempt-2/` | دليل | ملخصا المشغّل وسجلاه المنقّحان وتقريرا TRX لمحاولتي WAL المنفردتين (الأولى `-NoBuild` موثقة، الثانية بناء كامل نهائي) |
| `.scratch/multi-school/wave-10/recovery-runbook-evidence/static-guard/` و`adjacent/` و`final-default/` | دليل | TRX تشغيلات Wave10 والمجاورة (آثار مؤقتة خارج المستودع، ثم آثار افتراضية داخل المستودع على الكود النهائي) |

لم أعدّل أي كود إنتاج (`Pencil2.Server`/`Application`/`Domain`/`Infrastructure*`/`Contracts`) ولا `csproj` ولا لقطة مخطط. **لذلك لا حاجة، لهذا المسار وحده، لإعادة بناء/نشر على الخادم المركزي**؛ لكن ملفات خادم تغيّرت في الشجرة المشتركة من وكلاء متوازين/المنسّق (انظر §وصلة الربط)، فعلى المنسّق كالمعتاد إعادة البناء والنشر بالتنسيق عند الدمج — ولم يحدث أي نشر مني.

## ما نُفّذ فعلاً

**برمجياً ومجرّباً في هذا المسار:**

1. سكربت PITR المحمي بالحراس المذكورة في الجدول، مع الحفاظ على كل العقود المثبتة سلفاً: `pitr_probe`، `simulationOnly`، `acceptedForOperations = $false`، `report-claims-operational-acceptance`، `127.0.0.1`، رموز `wal_level/archive_command/pg_basebackup/recovery_target_time/restore_command/recovery_target_action/pg_switch_wal/EvaluateReport/ProposedRpoMinutes`، وغياب المواضع الممنوعة حرفياً (تحقق آلي يدوي موثق في §الاختبارات، وستثبته الاختبارات الثابتة المجاورة عند تشغيلها).
2. تمرين مسبار حي كامل للسكربت بأوضاعه الستة على مختبر SCRAM جديد (الأرقام في §الاختبارات)، شاملاً استخراج قاعدة واحدة ببصمة في كل تمرين وتقييم تقرير مستقل وحذف المختبر بعد تحقق pid/المسار.
3. تمديد اختبار المخطط الكامل: ملفات قبل/بعد الهدف للسجل والمدرستين ببيان SHA-256 (عدد + بصمة)، إثبات غياب ملفات بعد الهدف من المسترجَع وحضورها بمصدر أ الحي، مدد منفصلة خمس (`backupMs`, `restoreStartMs`, `restoreUntilReadyMs`, `pgVerifyBackupMs`, `invalidateMs`, `filesVerifyMs` — الأخيرة سادسة لمرحلة الملفات)، وإبطال جلسة ب القديمة بـ401 بعد رفع الجيل في السجل المسترجَع مع دخول جديد يقرأ ويكتب، وثبات مدرسة أ كما قبل (جيل وجلسة وصفوف وملفات). نجاحٌ لمجرد «ليس 500/ليس 403» غير موجود: كل مرحلة تُثبت بقيمة/صف/بصمة محددة.
4. اختبارات Wave10 الجديدة (حراس فعلية + عقود + فرق نقي) وملف الدليل العربي بالأقسام المطلوبة.

**لم يُنفَّذ وبقي قراراً بشرياً/تشغيلياً:** انظر §ما بقي صراحة. خصوصاً: لا اعتماد D03 بأي صيغة، ولا خدمة إبطال جلسات آلية إنتاجية، ولا تخزين خارجي داخل المغرب مُفعَّل ولا تدوير/احتفاظ مجدول، ولا تحويل وجهة حي، ولا تعديل على Linux الإنتاجي لمساعدات `.cmd`.

## الاختبارات المنفذة ونتائجها الحقيقية

الثنائيات الموصوفة تحققت أولاً: `initdb (PostgreSQL) 19.0` و`postgres (PostgreSQL) 19.0` من `%TEMP%\pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin`. كل مختبراتي جديدة تحت `%TEMP%` بأسماء تحمل `wave10-path7` وعشوائية GUID، على `127.0.0.1` بمنافذ حرة، SCRAM، وبـ `PENCIL2_REQUIRE_POSTGRES_TESTS=1` و`-p:XunitMaxParallelThreads=1` لتشغيلات dotnet.

### حراس السكربت يدوياً (قبل الاختبارات الآلية)

| الاستدعاء | الخروج | الأثر |
|---|---|---|
| بلا `-Mode` مع `-LabRoot` مؤقت جديد | 2 | «No operation performed» والمجلد لم يُنشأ |
| `-Mode None -LabHost 203.0.113.7` (بعد إصلاح `Fail-Usage`) | 2 | رفض Non-loopback والمجلد لم يُنشأ |
| `-Mode InitSource` دون تأكيد | 2 | رفض يطلب `-ConfirmSyntheticLab` والمجلد لم يُنشأ |
| `-Mode InitSource` بتأكيد و`-LabRoot` تحت المستودع (خارج الجذر) | 2 (`Fail-Usage` نفسه؛ اليدوي الأول قبل الإصلاح أظهر الخروج 1 لعطب `Write-Error` الموثق أعلاه، وبعده 2) | رفض «controlled operations root» والمجلد لم يُنشأ |

### تمرين المسبار الحي للسكربت المحمي (محاولة أولى ناجحة، بلا إعادة)

مختبر `%TEMP%\pencil2-wave10-path7-pitr-lab-88c1f998`، مصادر 50419/50420/50421، SCRAM:

| الخطوة | الخروج | القياس/الدليل |
|---|---|---|
| `InitSource` | 0 | `auth=scram-sha-256`؛ `clusterSystemIdentifier` سُجل في `lab-info.json` |
| `BaseBackup` | 0 | manifest=True، `pgVerifyBackupExit=0`، `pgVerifyBackupMs=1007` |
| `Exercise SchoolB` | 0 | `withinProposedTargets=true`، `rpoSeconds=2`، `rtoSeconds=23`، تحقق قبل الاسترجاع 998ms خروج 0، `restoreUntilReadyMs=12530`، `postRestoreVerifyMs=2183`، `clusterIdentityMatch=true`، بصمة الاستخراج `77fb90ad…a4` |
| `Exercise Registry` | 0 | `rpoSeconds=2`، `rtoSeconds=23`، تحقق 1014ms، `restoreUntilReadyMs=13252`، `postRestoreVerifyMs=1826`، هوية مطابقة، بصمة `a06c799d…01c` |
| `EvaluateReport` (SchoolB) | 0 | `withinProposedTargets=true`، `simulationOnly=true`، `acceptedForOperations=false` |
| `Cleanup` بالتأكيدين + `-RemoveLabRoot` | 0 | أُوقف عنقود المصدر بعد تحقق pid/مسار وحُذف المختبر (`labExists=False`)؛ `initdb --version` بعده ما زال 19.0 |

الأدلة المنسوخة قبل الحذف في `.scratch/multi-school/wave-10/recovery-runbook-evidence/pitr-drill/` (تقارير `o05-schoolb-20261214T200204.json` و`o05-registry-20261214T200235.json` وفحصا WAL و`eval-schoolb.json` و`lab-info.json` و`backup-info.json`، بصمة `backup-info.json` ‏SHA-256‏ `A9F32F5A…21E`).

### البناء والاختبارات الآلية (كل المحاولات كما حدثت، بلا محو)

| المحاولة | الأمر/المرشح | النتيجة الحقيقية |
|---|---|---|
| بناء 1 | `dotnet build Pencil2.Server.Tests.csproj` بآثار مؤقتة خاصة | فشل 3 أخطاء محللات في كودي أنا (`xUnit2013` ×2 لعدّ حجم مجموعة، `CA1859` لنوع إرجاع) — أُصلحت في ملفي |
| بناء 2 | نفسه | **نجح 0 تحذير/0 خطأ** (31.6s) بعد إصلاح أحد الوكلاء المتوازين لملفه |
| Wave10 محاولة 1 | `dotnet test --filter Wave10WalRecoveryRunbookTests` بـ `PENCIL2_REQUIRE_POSTGRES_TESTS=1` | فشل بناء في ملف وكيل متوازٍ جديد حينها (`Wave10FirstSetupProgressAuthTests.cs`: CS1061/CS9113/CS0246/xUnit2031) — لم ألمسه ولم أتبنَّ نتيجته |
| بناء 3 و4 و5 و6 | إعادة بناء متكررة | فشل واحد ثابت في ملف المنسّق المشترك `Pencil2.Server/Tenancy/TenantHosting.cs` (`CS0103: NpgsqlDbType` سطر 106؛ الملف لم يُمس منذ 20:04) — لم ألمسه ووثّقت كل محاولة؛ أصلحه مالكه 20:15:46 فنجح البناء الكامل بعده **0/0** (25.34s) |
| Wave10 (بناء موثّق سابق) | `--filter Wave10WalRecoveryRunbookTests` بـ `--no-build` على آثار البناء الناجح 0/0 (`existingArtifacts`)، `PENCIL2_REQUIRE_POSTGRES_TESTS=1` | **14/14 ناجحة** (5.93s)، خروج 0 — شاملة حراس الرفض الأربع الفعلية عبر pwsh |
| مجاورة بآثار مؤقتة | `Wave8RecoveryStaticTests` + حالات Batch11 O05 النقية | **19/20**: الناجحة كل عقود Wave8 والمحاسبة والجلسات والبيان؛ الفاشلة الوحيدة `PitrScriptsDeclare...` بيئياً (`Could not locate ... above <TEMP artifacts>` لأن محددها يصعد من مجلد آثار خارج المستودع) — تحققت آلياً بفحص رموز أن كل توكيناتها حاضرة والممنوعات غائبة، وأُغلقت في التشغيل النهائي أدناه |
| WAL محاولة 1 (منفرد) | مشغّل الموجة 9 بـ `-LabPrefix pencil2-wave10-path7-wal-lab- -EvidenceDir attempt-1 -NoBuild -ExistingArtifactsPath <آثار البناء 0/0>`، مختبر SCRAM منفذ 63382 | **1/1 ناجحة** (1m42s؛ مجموع الاختبار 1.7727 دقيقة) خروج مشغّل 0: `backupMs=41858 restoreStartMs=12297 restoreUntilReadyMs=14543 pgVerifybackupExit=0 pgVerifyBackupMs=1179 invalidateMs=1400 filesVerifyMs=17 segments=6`، جيل B ‏1→2 وأ ‏1/1، بصمتا السجل/ب `7ed08eb0…63`/`989bc737…51` (عدد 1 لكلتيهما)، `labDeleted=True` |
| WAL محاولة 2 (منفرد، كود نهائي) | المشغّل نفسه بلا `-NoBuild` (يبني كاملاً في آثار مؤقتة ثم يحذفها)، مختبر منفذ 53936 | **1/1 ناجحة** (1m44s؛ 1.7990 دقيقة) خروج 0: `backupMs=43826 restoreStartMs=12237 restoreUntilReadyMs=14488 pgVerifyBackupMs=1239 invalidateMs=1417 filesVerifyMs=15 segments=6`، البصمات نفسها حرفياً، `labDeleted=True` |
| نهائي بآثار افتراضية | `dotnet test` بلا `--artifacts-path` (بناء كامل حالي، `PENCIL2_REQUIRE_POSTGRES_TESTS=1`) بمرشح Wave10 + Wave8 + محدد Batch11 | **26/26 ناجحة** (4s)، خروج 0 — يغلق حالة محدد المواضع البيئية (14 Wave10 + 11 Wave8 + 1 Batch11) |

مسارات TRX وبصمات SHA-256: `static-guard/dotnet-test.trx` ‏`B0C97CD9E0204B076D4AE457EB78625F75ADC9FA294FB56FE11C9F7F8106B430`؛ ‏`adjacent/dotnet-test.trx` ‏`42D0335E0D4AAB8282A6650C37416AFC8B8E82AFB13ACDD13F873F1B7B6D0F3B`؛ ‏`attempt-1/dotnet-test.trx` ‏`93CB4DA807E2AC791573596D4B23E35515D450FC78D1FB64192F9CDEE870D7B8` (مطابق لملخص المشغّل)؛ ‏`attempt-2/dotnet-test.trx` ‏`C73616D636C78FA04652FB89AD72FA1087F29975A1D3B6DDAB0A597D3C7552D0`؛ ‏`final-default/dotnet-test.trx` ‏`CDA8007E4493E37280AB74D4B5E10617776A704B06A718608E82AFE7DA8FA9AB`. كلها تحت `.scratch/multi-school/wave-10/recovery-runbook-evidence/`. سجل WAL منقّح: لا `Password=` فيه (فحص آلي). تحفظ موثّق: محاولة WAL الأولى والمجموعتان الأوليان على DLL خادم من البناء الناجح 0/0 قبل عطب `TenantHosting.cs` (20:04) لأن الشجرة الحية كانت محظورة بملف مشترك لست مالكه؛ أُعيدت الحالات الحاسمة على الكود النهائي (محاولة 2 + النهائي 26/26) فلا نتيجة معتمدة على البناء القديم وحده.

## وصلة الربط المطلوبة من المنسّق في الملفات المشتركة

**لا رقعة مشتركة مطلوبة ليعمل هذا المسار** — كل تعديلاتي في ملكيتي، والسكربت والدليل والاختبارات مستقلة.

للدمج/التعزيز إن شاء المنسّق:

1. **استبعادات CI لاختبارات Wave10 الجديدة** (نمط age/O06 الواعي): حالات الاستدعاء الفعلية في `Wave10WalRecoveryRunbookTests` (أسماء الدوال الأربع: `DefaultModePerformsNoOperationAndCreatesNothing`, `MutatingModeWithoutConfirmationIsRefusedBeforeCreatingLab`, `NonLoopbackHostIsRefusedInLabContext`, `LabRootOutsideOperationsRootIsRefused`) تتطلب مضيفاً بـ `pwsh`؛ والاختبار الحي الموسع (`HttpLoginReadWriteAfterPhysicalWalRestoreOfSchoolBWhileSchoolAUnaffected`) يتطلب مشغّل المختبر وثنائيات PG19 (كما في الموجة 9). إضافتها لقوائم CI المُلزمة أو استبعادها بالاسم قرار منسّق في `dotnet.yml`/`verify_required_tests.py` — لم ألمسهما.
2. **تنبيه خادم:** لم أغيّر مصدر خادم في مساري، لكن الشجرة المشتركة تغيّرت من وكلاء متوازين ومنسّق أثناء عملي (منها `TenantHosting.cs`)؛ على المنسّق إعادة بناء `Pencil2.Server` ونشره على الخادم المركزي بالتنسيق عند الدمج كالمعتاد. لم يحدث أي نشر مني.
3. استعمال مشغّل الموجة 9 من موجة 10 موثق في الدليل (§الخطوات ب) بوسيطي `-LabPrefix`/`-EvidenceDir`؛ لا حاجة لنسخة مشغّل ثانية.

## مقارنة المقاس بالمقترحات D03 (فرق فقط، لا حكم)

المقترحات غير المعتمدة: فقد أقصاه 15 دقيقة (900 ثانية) لكل من السجل والمدرسة، استرجاع مدرسة ساعتان (7200 ثانية)، استرجاع سجل 30 دقيقة (1800 ثانية)، صيانة مخططة 15 دقيقة، توقف بث عند فقد التفويض 5 ثوانٍ.

| المؤشر | المقاس (مسبار) | المقاس (مخطط كامل) | الفرق الحسابي عن المقترح |
|---|---|---|---|
| RPO | SchoolB‏ 2s، Registry‏ 2s | إثبات دلالي: قبل الهدف حاضر بعدد 1 وبصمة لكل من السجل وب، وبعد الهدف غائب (لا رقم ثوانٍ مطبوع في الاختبار الكامل) | مسبار: 898s دون المقترح لكل هدف؛ الكامل: لا رقم للمقارنة |
| RTO مدرسة | 23s (كشف→تحقق) | مجموع مراحل مقاسة 17159ms ≈17.159s (محاولة 2) | 7182.841s دون المقترح (حساب فقط على مجموع مراحل) |
| RTO سجل | 23s | العنقود الحامل للسجل استُعيد بالمجموع نفسه 17159ms | 1782.841s دون المقترح (حساب فقط) |
| صيانة مخططة / توقف البث | لا قياس في هذا المسار | لا قياس في هذا المسار | — |

مراحل المخطط الكامل (محاولة 2 النهائية): `backupMs=43826`، `restoreStartMs=12237`، `restoreUntilReadyMs=14488`، `pgVerifyBackupMs=1239` (خروج `pg_verifybackup` ‏0)، `invalidateMs=1417`، `filesVerifyMs=15`، 6 مقاطع WAL. بصمتا قبل الهدف: سجل `7ed08eb0b8b60ac4d7bc9a9867137e22e4fb40ec6e439644994ea946f1c13863` (عدد 1)، مدرسة ب `989bc737003e1052ef3cb96d3e86fd580d2af0d7e7fc1b3de1bb7b957741a51d` (عدد 1)، لقطة أ `1a9671f301eafc045eca435097f87bd7451c3ddbc4db9279f3d177268629aaf2`. محاولة 1 قريبة جداً (17139ms مجموع مراحل) وبالبصمات نفسها. **لا حكم ولا اعتماد**: هذه أرقام مختبر ببيانات اصطناعية صغيرة على جهاز عمل واحد؛ اعتماد الأهداف وحدود القبول قرار D03 البشري.

## ما بقي صراحة كقرار بشري/تشغيلي

- **D01–D08 مفتوحة كلها** (خصوصاً D03 أهداف الفقد/الاسترجاع والصيانة والبث، D07 الحوادث، D08 الأمن)؛ الدفعة 13 لم تُفتح؛ لا توقيع مراجع. الفروق في الجدول أعلاه حساب، لا قبول.
- **تخزين خارجي داخل المغرب وتدوير مجدول وتنبيهات** (مواضع النسخ المنفصلة، مدد الاحتفاظ/الإتلاف، موقع مفاتيح الاستعادة، مالك التنبيه عند تأخر WAL أو انقطاع السلسلة) قرارات تشغيل مع D02؛ الدليل يوثق الاقتراح وأدوات الفحص الجاهزة ولا يفعّل شيئاً إنتاجياً.
- **أتمتة إبطال الجلسات إنتاجياً** (خدمة تربط رفع الجيل بعملية الاسترجاع مع تدقيق وحذف الجلسات المسترجعة ومراجعة الإيصالات/المسودات بعد الهدف) قرار D03/D07/D08؛ المثبت مختبرياً هو خطوة المشغّل وإثبات الرفض 401.
- **استخراج مدرسة واحدة إلى توجيه حي** (تبديل الوجهة في سجل حي، تفريغ المجمعات، إعادة فتح الكتابة، الاحتفاظ بالقاعدة السابقة للرجوع) قرار D03/D04؛ هنا العزل والاستخراج الموقّع فقط ثم إيقاف وحذف.
- **اتساق الملفات عند اللقطة إنتاجياً** (تجميد كتابة ملفات أو مراجع إصدارات داخل القاعدة) وتكييف مساعدات الأرشفة/الاسترجاع لـ Linux غير منفذين؛ مساعدات Windows الحالية مقيدة بالمختبر.
- **تاريخ الفشل العابر يبقى:** فشل HTTP 500 في الموجة 9 (تشغيل الوكيل 7 الثاني، قبل أي استرجاع، تحت حمل متوازٍ) مسجل في تقريرها ولم يمحُه أي تشغيل لاحق؛ أي فشل عابر في تشغيلاتي أعلاه مسجل كما حدث بجانب إعادة التشغيل إن حدثت.

## تأكيد تنظيف المختبرات

- مختبر مسبار السكربت (`pencil2-wave10-path7-pitr-lab-88c1f998`): أُوقف عنقوده بعد تحقق pid/مسار وحُذف بجذر المختبر كاملاً، ثم تحقق أن `initdb --version` ما زال `(PostgreSQL) 19.0` وأن تثبيت الثنائيات الموصوف لم يُحذف ولم يُعدَّل.
- مختبرات حراس السكربت اليدوية/الآلية: لم تُنشأ أصلاً (رفض قبل الإنشاء، وتحقق `Test-Path=False`).
- مختبرا الاختبار الكامل عبر HTTP (`pencil2-wave10-path7-wal-lab-<guid12>`، منفذا 63382 و53936): المشغّل أوقف عنقود المصدر بعد تحقق `postmaster.pid` (حالة `stopped`) وحذف مختبره فقط بعد تحقق العلامة/البادئة/الجذر (`labDeleted=True` في المحاولتين)، والعنقود المسترجَع أوقفه الاختبار نفسه. فحص لاحق: صفر مجلدات `pencil2-wave10-path7-wal-lab-*` وصفر `pencil2-wave10-path7-pitr-lab-*` في `%TEMP%`، و`initdb --version` ما زال `(PostgreSQL) 19.0`.

## ملخص مضغوط

حمّيت سكربت PITR (افتراضي آمن، تأكيدان، جذر/loopback، هوية عنقود، `pg_verifybackup` وسلسلة WAL قبل الاسترجاع، حذف مقيد بالملكية) ومددت اختبار WAL الكامل بملفات السجل/المدرستين البصمية ومدد المراحل الست وإبطال الجلسات الموثق، وكتبت دليلاً عربياً مجرباً بمقارنة فرق فقط عن مقترحات D03 غير المعتمدة. النتائج الصادقة كاملة: بناء أول بثلاثة أخطاء محللات في كودي أُصلحت؛ بناءان متعاقبان حظرهما WIP وكلاء متوازين في ملفات ليست لي (منها ملف المنسّق المشترك `TenantHosting.cs` ‏CS0103 حتى أصلحه مالكه 20:15:46) ثم بناء كامل 0/0؛ مسبار حي 6/6 خروج 0؛ Wave10 ‏14/14؛ مجاورة بآثار مؤقتة 19/20 (الفشل محدد مواضع بيئي أُغلق نهائياً)؛ WAL منفرد 1/1 مرتين (بناء موثّق سابق ثم كود نهائي كامل) ببصمات ملفات متطابقة؛ نهائي بآثار افتراضية 26/26. كل المختبرات أُوقفت بعد تحقق pid وحُذفت، والثنائيات 19.0 سليمة. لا إنتاج، لا نشر، D01–D08 والدفعة 13 كما هما.
