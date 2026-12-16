# ملاحظات على تدقيق Gemini 4 Neon High

هذه نسخة من تقرير المراجع بتاريخ 16 دجنبر 2026. أُضيف هذا التوضيح قبل نص التقرير لتمييز ما أثبته فحص الشيفرة عن الوقائع التشغيلية.

- طُبّق الترحيل 0011 على قاعدة المدرسة الحالية في النشر السابق وتحققت جاهزية الخادم. ما زال فحص التحويل إلى الترخيص الشخصي 17A موضوعاً منفصلاً. لا يُستنتج غياب إعدادات الإنتاج من غيابها عن المستودع.
- اختُبر استلام البريد محلياً لرمز التحقق. اعتراض P1-1 يتعلق بإشعارات القرارات المؤجلة، وله مسار مختلف.
- يُحيل الاشتباه في تكرار التجربة الطلب للمراجعة. لا يثبت ذلك حرمان المدير نهائياً. يجب إثبات قبول خلف مؤهل على جهاز مشترك دون كشف بيانات السلف.
- أظهر فحص الاختبار وجود اشتراك قديم مصطنع لخانة التجربة. يجب تكرار السيناريو بدونه وعند إعادة فتح التجربة بعد إضافة موظف. لا تمثّل سيناريوهات الأثر الواردة أدناه حوادث إنتاج مثبتة.
- التقرير للمراجعة فقط. لم تُطبّق توصياته. عند إصلاح مسار الاستلام يظل الأرشيف مغلقاً أثناء التجربة. لا يجوز اعتبار موافقة المالك على طلب المؤسسة إذناً لاستعادته.

---

# تقرير المراجعة التقنية والوظيفية — خطة الترخيص الشخصي وتعدد المؤسسات في نِبراس

**نطاق المراجعة:** مراجعة قراءة فقط للشيفرة الحالية (الالتزام [9ecf1aab](D:/Projects/dotnetschool) وما يليه من تعديلات غير ملتزم بها وغير متتبعة في `deploy/postgresql/`) ومطابقتها مع [spec.md](D:/Projects/dotnetschool/.scratch/director-personal-license/spec.md) و[implementation-plan.md](D:/Projects/dotnetschool/.scratch/director-personal-license/implementation-plan.md) و[contracts.md](D:/Projects/dotnetschool/.scratch/director-personal-license/contracts.md) و[verification.md](D:/Projects/dotnetschool/.scratch/director-personal-license/verification.md) و[ADR 0004](D:/Projects/dotnetschool/docs/adr/0004-four-school-roles.md) و[ADR 0005](D:/Projects/dotnetschool/docs/adr/0005-director-personal-licence-and-platform-owner.md)، بالاستئناس بنتائج [local-review.md](D:/Projects/dotnetschool/.scratch/director-personal-license/local-review.md) و[flow-review.md](D:/Projects/dotnetschool/.scratch/director-personal-license/flow-review.md) والتحقق المباشر من الشيفرة. لم تُعدَّل أي ملفات ولم يُجرَ أي اتصال بالإنتاج.

---

## 1. الخلاصة التنفيذية والحكم

- **حكم جاهزية التجربة المحدودة المغلقة (بيئة اختبار معزولة على PostgreSQL 19 ببيانات اصطناعية):** **غير جاهزة بعد للرحلة الشاملة (جزئية فقط).** يمكن تجربة مسار *المؤسسة الجديدة ← الاشتراك ← التفعيل الأول ← نقل عمل التجربة* جزئياً مع تهيئة يدوية لصفوف المالك وحوض التجربة واشتراك مؤسسي مصطنع لخانة التجربة؛ لكن **رحلة الانتقال والأرشفة والاستلام وتعليق/إعادة اعتماد المكاتب، وتجربة الخلف على جهاز السلف، وإرسال إشعارات القرارات بالبريد** تنقطع أو تفشل عملياً في الشيفرة الحالية.
- **حكم جاهزية الإطلاق أو التفعيل التشغيلي على الإنتاج (`https://nibras.flashhub.net/`):** **غير جاهز (ممنوع الإطلاق).** توجد نواقص حرجة (P0) في الربط بين الخادم والعامل والأرشيف والاستعادة والمكاتب، وغياب تام لتفعيل البنية التشغيلية (أدوار الإنتاج، جدولة العامل، الدليل الخارجي الموقّع، بوابة 17A اليدوية، واختبار SMTP خارجي بـ STARTTLS).
- **سلامة الوضع اليومي الحالي:** ميزة الترخيص الشخصي مغلقة افتراضياً (`DirectorLicensing:Enabled = false` و`PENCIL2_DIRECTOR_LICENSING_ENABLED` غير مضبوط)، وإعداد [appsettings.json](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/appsettings.json:1) ما زال `ServerPilot.Enabled = true` دون مساس بتشغيل اليوم.

### التمييز بين جاهزية الشيفرة والتفعيل التشغيلي

| البُعد | الحالة الحالية | ما يلزم قبل الانتقال للمرحلة التالية |
|---|---|---|
| **جاهزية الشيفرة (Code Readiness)** | **متقدمة في النواة والسياسات، ناقصة في الربط الشامل.** نُفّذت هياكل قوية للسجل المركزي، مصادقة المالك بـ TOTP وتحديات القرار أحادية الاستخدام، محرك الاستحقاق وتقويم الدار البيضاء، قارئ `ListEleve`/`RH`، طلبات المؤسسة والاشتراك، لوحة `/platform` العربية، نقل جداول العمل في 12B، وحاجز الوثائق في Windows. لكنها تتعثر في **إغلاق الحلقات بين المكوّنات** (النتائج P0–P2 أدناه). | سدّ الثغرات P0 وP1 (الأرشيف/الاستلام، المكاتب، عزل استحقاق التجربة، إلغاء إشعارات القرارات، تجربة الخلف على جهاز السلف، المسارات الناقصة في الخادم وWindows، وحالات ما بعد حذف الأرشيف). |
| **التفعيل التشغيلي (Operational Activation)** | **غير مهيّأ (`غير متحقق`).** لا توجد وحدات `systemd`/جدولة لـ `--director-lifecycle run-once`، ولا تعريف لمتغيرات الأدوار الأربع أو `PENCIL2_LIFECYCLE_CS` في [deploy/postgresql/](D:/Projects/dotnetschool/deploy/postgresql)، ولا أداة CLI لتهيئة المالك الأول أو حوض التجربة أو تطبيق 17B، ولا ربط بين `backup.sh`/الاستعادة وبين الدليل الخارجي، ولا تقرير تكافؤ واستعادة معزول للإنتاج (17A)، ولا اختبار SMTP خارجي حقيقي. | إنشاء أوامر التهيئة والتشغيل، ربط الدليل الخارجي الموقّع بالخادم/العامل والنسخ والاستعادة، تنفيذ بوابة 17A اليدوية على لقطة معزولة، اختبار SMTP عبر STARTTLS حقيقي، وتجربة عميلَي Windows فعليين مع مكتبين وعميل قديم، ثم إعادة بناء ونشر `Pencil2.Server` مع تطبيق `0011` و`director-apply-schema` و`director-grant-features`. |

---

## 2. النواقص والملاحظات مرتّبة حسب الخطورة

### حرج (P0)

#### P0-1. دورة حياة الأرشيف وتسليم المؤسسة القائمة غير موصولة بالعامل التشغيلي (الأرشيف يعلق في `Archiving` بلا ختم ولا استعادة ولا تفعيل للخلف)
- **الأدلة:**
  - [DirectorTransferLifecycleService.cs:445-451](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Transfers/DirectorTransferLifecycleService.cs:445) يدرج صف الأرشيف في `director.archives` بحالة `Archiving` فقط.
  - [DirectorLifecycleComposition.cs:119-145](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/LifecycleWorker/DirectorLifecycleComposition.cs:119) يشغّل في العامل فقط: `transferService.RunDueAsync` ثم `archiveService.SweepDueAsync` ثم `DirectorFirstActivation.RunAsync`.
  - [DirectorArchiveLifecycleService.cs:77](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Archives/DirectorArchiveLifecycleService.cs:77) (`SealAsync`) و[L247](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Archives/DirectorArchiveLifecycleService.cs:247) (`BeginRestoreAsync`) و[L370](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Archives/DirectorArchiveLifecycleService.cs:370) (`CompleteRestoreAsync`) و[L519](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Archives/DirectorArchiveLifecycleService.cs:519) (`BeginPurgeAsync`) **لا يستدعيها أي ملف داخل `dotnet/src/`**.
  - [DirectorArchivesContracts.cs:105-120](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Archives/DirectorArchivesContracts.cs:105): لا يوجد أي تنفيذ في `dotnet/src/` للواجهتين `IDirectorArchiveExternalProof` و`IDirectorArchivePurgeExecutor`.
  - [DirectorArchiveLifecycleService.cs:217](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Archives/DirectorArchiveLifecycleService.cs:217) و[L478-L485](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Archives/DirectorArchiveLifecycleService.cs:478): `ReserveAsync` و`SweepDueAsync` يعملان فقط على `Sealed`، ولا يلمسان `Archiving`.
  - [DirectorFirstActivation.cs:20-31](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/LifecycleWorker/DirectorFirstActivation.cs:20) و[L118](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/LifecycleWorker/DirectorFirstActivation.cs:118) مقصور على `NewSchool` فارغة بلا أرشيف وبلا مستخدمين؛ ولا يوجد إجراء ينقل `AwaitingHandover -> Completed` أو ينشئ مستخدم الخلف المحلي بلا كلمة مرور أو يعيد `registry.tenants.status` إلى `Active`.
- **سيناريو الأثر:** عند مغادرة أول مدير، يُغلق الوصول وتنشأ سطراً في `director.archives` بحالة `Archiving` وتبقى المؤسسة عالقة فيها للأبد: لا تُختم الأرشيفات مادياً، ولا يعمل مؤقت انتهاء الـ 90 يوماً (`PurgePending`/`PurgeOverdue`)، ويرفض الخادم (409) أي محاولة استلام من خلف مشترك، وحتى لو استُبدلت الحالة يدوياً بـ `Reserved` لا يوجد عامل يستعيد المؤسسة أو يفعّل تكليف الخلف.
- **الإصلاح المقترح:** إضافة خطوات العامل المستقل في `DirectorLifecycleComposition`/`DirectorLifecycleRunner` لتنفيذ: (1) ختم الأرشيف مادياً مع manifest والتحقق من الاتساق ثم استدعاء `SealAsync`، (2) مسار تسليم المؤسسة القائمة `Reserved -> Restoring -> Restored` مع إنشاء/ربط حساب الخلف المحلي بلا كلمة مرور وترقية تكليفه `Verified -> Active` وإغلاق طلب الالتحاق `AwaitingHandover -> Completed` وإعادة `registry.tenants.status='Active'`، و(3) ربط `IDirectorArchiveExternalProof` بسجل الإلغاءات الخارجي (مع إبقاء `PurgeExecutionEnabled=false` افتراضياً).
- **اختبار القبول:** اختبار تكاملي على PostgreSQL 19 (بلا حقن SQL يدوي لحالات الأرشيف) يبدأ بمغادرة المدير أ، ويشغّل العامل حتى `Sealed`، ثم يقدّم الخلف طلب التحاق واشتراكاً مدفوعاً ويحجز الأرشيف ويستلمه عبر العامل، ويفتح جلسة مدرسية فعلية دون إحياء جلسات السلف أو المكاتب، مع مسار موازٍ يتجاوز الـ 90 يوماً فيصل تلقائياً إلى `PurgeOverdue`.

#### P0-2. تعليق المكاتب لا يعلّق حسابات الموظفين ولا يستخدم جدول التعليق، وغياب تام لمسار وواجهة إعادة اعتماد المكاتب فرادى
- **الأدلة:**
  - [DirectorTransferLifecycleService.cs:547-594](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Transfers/DirectorTransferLifecycleService.cs:547) و[L818-L826](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Transfers/DirectorTransferLifecycleService.cs:818): `SuspendOfficesAsync` تعدّل فقط صفوف `settings` (`office_binding.device.*` و`enrollment.*`) حيث `createdByUserId == localUserId`. **لا تُعلّق صفوف الموظفين في `public.users`** (الناظر/الحارس العام/المختص) ولا تكتب في `public.office_binding_suspensions` الذي أنشأه [0011_DirectorLicenseSessionBinding.cs:67-98](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261215100000_0011_DirectorLicenseSessionBinding.cs:67).
  - [OfficeBindingStore.cs:564-662](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/OfficeBindingStore.cs:564): الدالتان `SuspendBindingForAssignmentAsync` و`ClearAssignmentSuspensionAsync` غير مستدعتين في أي مكان بالشيفرة.
  - لا توجد المسارات المقررة في [contracts.md:96](D:/Projects/dotnetschool/.scratch/director-personal-license/contracts.md:96) (`GET /api/v1/admin/offices/suspended` و`POST /api/v1/admin/offices/{id}/reapprove`) في الخادم ولا في [DirectorLicensingHttpClient.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/DirectorLicensing/DirectorLicensingHttpClient.cs).
- **سيناريو الأثر:** (1) أي ربط مكتب أنشأه مدير أسبق أو ترحيل سابق (`createdByUserId != localUserId`) لن يُعلّق عند القطع، (2) عند إعادة فتح المؤسسة للخلف، تظل حسابات الموظفين المحلية القديمة (`censeur`/`surveillant`/`specialiste`) نشطة في `public.users` بكلمات مرورها القديمة ويمكنها الدخول فور فك الربط أو تعطيل إلزامية الربط، (3) لا يملك الخلف أي طريق برمجي أو واجهة لإعادة اعتماد مكتب معلّق واحد مع إبقاء الثاني معلّقاً دون إحياء حساب معطّل سابقاً (`spec.md:19,159`، `V17`).
- **الإصلاح المقترح:** توسيع `SuspendOfficesAsync` لتعليق جميع روابط المكاتب النشطة بالمؤسسة وتسجيلها في `public.office_binding_suspensions`، وتعليق حسابات الموظفين المحلية المرتبطة بالتكليف مع تمييز سبب التعليق عن `disabled` الأصلي (وإبطال أجيال جلساتهم في `server_user_session_generations`)؛ ثم تنفيذ `GET /api/v1/admin/offices/suspended` و`POST /api/v1/admin/offices/{id}/reapprove` مع اشتراط بيانات دخول وربط جديدين وتضمينهما في `SubscriptionWritePolicy` وواجهة Windows.
- **اختبار القبول:** اختبار V17 كامل على PostgreSQL 19 بمؤسسة فيها مكتبان نشطان + حساب موظف معطّل سابقاً: بعد القطع والاستلام، يرفض الخادم دخول المكتبين والحساب المعطّل؛ ثم يعيد الخلف اعتماد مكتب واحد فقط عبر `reapprove` فيعمل بوسائل دخول وربط جديدة بينما يبقى الثاني معلّقاً والمعطّل سابقاً معطّلاً.

#### P0-3. خلل ربط استحقاق مساحة التجربة بمحرك التوجيه: التجربة تتطلب اشتراكاً مؤسسياً قديماً وتنهار عند إعادة الفتح إذا أُضيف موظف
- **الأدلة:**
  - [DirectorTrialSessions.cs:92](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/TrialAllocation/DirectorTrialSessions.cs:92) يوجّه `workspace` عبر `TenantRouter.ResolveAsync` الذي يستدعي [TenantRouter.cs:269-274](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Routing/TenantRouter.cs:269) (`AdmissionGate.RequireAllowedAsync`) ثم [DirectorEntitlementEvaluator.cs:71-79](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Entitlements/DirectorEntitlementEvaluator.cs:71).
  - لعدم وجود صف `director.entitlement_sources` لـ `workspace`، يمر القرار إلى وضع `Legacy` فيقرأ `registry.tenant_subscriptions`؛ ولذلك اضطر الاختبار [HostTests.DirectorLicensing.cs:253-254](D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/HostTests.DirectorLicensing.cs:253) إلى حقن صف اشتراك قديم لمدة 60 يوماً لخانة التجربة كي لا تُرفض!
  - [DirectorTrialSessions.cs:108-109](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/TrialAllocation/DirectorTrialSessions.cs:108) يستدعي [DirectorFirstActivation.cs:119-123](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/LifecycleWorker/DirectorFirstActivation.cs:119) الذي يشترط `NOT EXISTS (SELECT 1 FROM public.users WHERE name<>@name)`.
- **سيناريو الأثر:** (1) في التشغيل الحقيقي دون حقن اشتراك مؤسسي مزيف في `registry.tenant_subscriptions` تُرفض كل خانات التجربة بـ 503/403 عند الفتح أو الكتابة رغم أهلية المدير، أو تنتهي صلاحيتها عند تاريخ الاشتراك المزيف لا عند نهاية الـ 30 يوماً؛ (2) إذا أنشأ المدير موظفاً داخل مساحة التجربة ثم أغلق التطبيق وأعاد فتح التجربة في اليوم التالي، يفشل الفتح باستثناء `FirstActivationRequiresEmptySchool`.
- **الإصلاح المقترح:** تمييز `TenantKind == "Trial"` داخل `TenantRouter`/`DirectorTenantEntitlementEvaluator` بحيث تُحكَم خانة التجربة مباشرة عبر `director.trials` + `director.trial_workspaces` (لا `registry.tenant_subscriptions`)، واستبدال استدعاء `DirectorFirstActivation.EnsurePasswordlessUserAsync` في `DirectorTrialSessions.OpenAsync` بإجراء يقبل وجود مستخدمي فريق داخل مساحة التجربة النشطة بعد التحقق من أن المدير المحلي الموجود يخص نفس `director_account_id`.
- **اختبار القبول:** فتح مساحة تجربة دون أي صف في `registry.tenant_subscriptions`، تنفيذ كتابة وإنشاء مستخدم محلي، ثم إعادة فتح المساحة نفسها بنجاح، والتحقق من رفض الكتابة والقراءة فور بلوغ `ends_at` (720 ساعة) عبر `TimeProvider`.

#### P0-4. الدليل الخارجي وحاجز الاستعادة غير موصولين بمسار القطع/الحذف ولا بأوامر الترحيل والاستعادة
- **الأدلة:**
  - [DirectorLicenseRestoreGate.cs:32-137](D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/DirectorLicenses/Recovery/DirectorLicenseRestoreGate.cs:32) و[DirectorLicenseExternalLedger.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/DirectorLicenses/Recovery/DirectorLicenseExternalLedger.cs) لا يستدعيهما أي أمر في [Pencil2.Migrator/Program.cs:41-70](D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Program.cs:41) ولا العامل [DirectorLifecycleComposition.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/LifecycleWorker/DirectorLifecycleComposition.cs).
  - [backup.sh:443-457,496](D:/Projects/dotnetschool/deploy/postgresql/scripts/backup.sh:443) يعتمد على ملف موقّع خارجياً (`PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE` + `.sig`)، لكن لا شيء في الخادم أو العامل يكتب هذا السجل أو يوقّعه أو يربط أحداث `TransferCutoffEffective` و`OperationallyDeleted` به.
  - التعديلات غير الملتزم بها في [Publish-Nibras.ps1:256-286](D:/Projects/dotnetschool/deploy/postgresql/scripts/Publish-Nibras.ps1:256) و[nibras_release.py:216-367](D:/Projects/dotnetschool/deploy/postgresql/scripts/nibras_release.py:216) و[Test-NibrasRestoreStream.ps1](D:/Projects/dotnetschool/deploy/postgresql/scripts/tests/Test-NibrasRestoreStream.ps1) تخص فقط تجربة ترقية قاعدة مدرسة أحادية (`pencil2-postgres`) ولا تشغّل حاجز الاستعادة `DirectorLicenseRestoreGate` ولا تختبر استعادة السجل المركزي مع المدارس.
- **سيناريو الأثر:** استعادة نسخة احتياطية أقدم من قاعدة السجل بعد انتقال أو حذف جيل لن تُمنع تلقائياً في بيئة التشغيل، وقد تُعيد فتح جلسات أو تكليفات ملغاة أو أجيالاً محذوفة (`ADR 0005` القرار 5، `V19`/`V22`/`V31`).
- **الإصلاح المقترح:** إضافة أمر CLI في `Pencil2.Migrator` (`director-verify-restore` و`director-export-ledger`) وكتابة نقاط الإلغاء/الحذف في `director.revocation_checkpoints` ومصدرها الخارجي المستقل الموقّع من العامل، وإلزام سكريبتات الاستعادة (`verify-restore.sh` / `recovery-rehearsal.ps1` / `nibras_release.py`) بتشغيل الحاجز قبل فتح الخدمة.
- **اختبار القبول:** تشغيل قطع فعلي ثم استعادة لقطة أقدم عبر `pg_restore` واستدعاء أمر حاجز الاستعادة CLI: يرفض الفتح حتى تُطبّق الإلغاءات وتُبطل الجلسات ويُثبت تساوي أو ارتفاع `access_generation`، ويرفض تماماً عند غياب الدليل أو تلاعب بتوقيعه.

---

### عالٍ (P1)

#### P1-1. إلغاء صامت لكل إشعارات القرارات (الاشتراك، الانتقال، الاسترداد) في `director.outbox` عند تفعيل البريد أو البوابة
- **الأدلة:**
  - [SubscriptionRequestService.cs:568-570](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/SubscriptionRequests/SubscriptionRequestService.cs:568)، [DirectorTransferLifecycleService.cs:272-274](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Transfers/DirectorTransferLifecycleService.cs:272)، و[DirectorIdentityService.cs:192,356,450,493,576](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Identity/DirectorIdentityService.cs:192) تكتب صفوفاً في `director.outbox` بـ `source_kind = NULL`.
  - [DirectorNotificationStore.cs:237-260](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Notifications/DirectorNotificationStore.cs:237) يلتقط كل الصفوف `Pending` بلا تصفية على `source_kind`.
  - [DirectorDeliveryEligibility.cs:201-204](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Delivery/DirectorDeliveryEligibility.cs:201) يُعيد `false` لكل `source_kind` غير `License`/`Archive`، فيقوم [DirectorNotificationDelivery.cs:178-190](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Notifications/DirectorNotificationDelivery.cs:178) بإلغاء الصف صمتاً دون إرسال! كما أن [DirectorDeliverySmtpTemplates.cs:75-97](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Delivery/DirectorDeliverySmtpTemplates.cs:75) لا يدعم قوالب هذه الأحداث، و[DirectorDeliveryEligibility.cs:160-181](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Delivery/DirectorDeliveryEligibility.cs:160) يختار مستفيداً واحداً للأرشيف بدلاً من تنبيه المالك والخلف المتحقق منه معاً (`spec.md:165`).
- **سيناريو الأثر:** عند تفعيل `Delivery=Smtp` وعامل الإشعارات، تصل فقط تذكيرات انتهاء الترخيص/الأرشيف، بينما تُلغى صمتاً جميع إشعارات قبول/رفض/استكمال الاشتراك وإكمال النقل وإشعار تغيير الأمان بعد الاسترجاع (`SecurityChanged`).
- **الإصلاح المقترح:** توحيد أنواع `source_kind` وقوالبها (بإضافة `Decision`/`Security` مع فحص أهلية مناسب، وعدم إدراج رموز التحقق المرسلة فورياً في `director.outbox` بحالة `Pending` غير مسلّمة)، وتوسيع مُخطّط تنبيهات الأرشيف لإرسال تنبيه للمالك وللخلف معاً عند وجود خلف متحقق منه.
- **اختبار القبول:** تفعيل `DirectorNotificationHostedService` مع SMTP محلي، ثم اعتماد/رفض اشتراك وإتمام استرجاع وتنبيه أرشيف بوجود خلف، والتحقق من استلام رسائل نصية عربية خالية من البيانات المدرسية وعدم إلغاء أي صف صالح.

#### P1-2. حرمان الخلف الجديد من تجربته الشخصية عند سبق تجربة السلف أو استخدام حاسوب الإدارة نفسه
- **الأدلة:**
  - [DirectorTrialSessions.cs:28-30](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/TrialAllocation/DirectorTrialSessions.cs:28) يضبط `previous = true` إذا كان مدير **آخر** (`t.director_id <> a.director_id`) قد جرّب نفس المؤسسة، فيُوقفه [TrialAllocationService.cs:405-428](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/TrialAllocation/TrialAllocationService.cs:405) في `TrialReview` بدلاً من منحه التجربة (خلافاً لـ `spec.md:16,89,132`).
  - [DirectorLicensingViewModel.cs:1323-1327](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/DirectorLicensing/DirectorLicensingViewModel.cs:1323) يرفض فتح التجربة على أي حاسوب ما زال عليه ملف ربط مكتب محلي (`افتح التجربة من جهاز المدير غير المرتبط بمكتب`)، و[LoginWindow.xaml.cs:572-607](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/LoginWindow.xaml.cs:572) يرفض أيضاً جلسة التجربة لاختلاف `SchoolCode`/`TenantId` مع ربط المكتب المعلّق، ما يكسر حالة `spec.md:132,211` و`V04`/`V16`.
- **سيناريو الأثر:** خلف جديد يجلس في مكتب المدير السابق على حاسوب المؤسسة نفسه لا يستطيع بدء تجربته المجانية، إما بسبب تعليقه تلقائياً في `TrialReview` لتجربة سلفه أو بسبب رفض تطبيق Windows لوجود ربط مكتب قديم على الجهاز.
- **الإصلاح المقترح:** إزالة شرط `t.tenant_id = a.tenant_id AND t.director_id <> a.director_id` من كشف الاشتباه في `DirectorTrialSessions.AllocateAsync` (الاشتباه يخص هوية المدير نفسه فقط)، والسماح في `DirectorLicensingViewModel` و`LoginWindow` بفتح جلسة **مساحة التجربة المعزولة** بدون إرسال ترويسة ربط المكتب وبمعزل عن ربط المكتب المحلي للمؤسسة المؤرشفة.
- **اختبار القبول:** سيناريو V04+V16 مشترك: خلف جديد على نفس جهاز Windows المرتبط بمؤسسة أ المؤرشفة (التي سبق لسلفه التجربة فيها) يحصل على مساحة تجربة مستقلة ويفتحها بنجاح دون ظهور أي صف من أرشيف أ ودون إلغاء تعليق مكاتب أ.

#### P1-3. تعارض بعد حذف الأرشيف (ما بعد 90 يوماً): حجب دائم لفتح المؤسسة ولاعتماد نقل عمل التجربة
- **الأدلة:**
  - [SchoolSessionRegistry.cs:383-400](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/SchoolSessions/SchoolSessionRegistry.cs:383) و[SchoolSessionPolicy.cs:203-204](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/SchoolSessions/SchoolSessionPolicy.cs:203): `IsBlockingArchive` يرفض الفتح ما لم تكن الحالة `Restored` حصراً، فيرفض `OperationallyDeleted` و`BackupExpiryVerified`.
  - [DirectorMergeApprovalService.cs:346-350](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/MergeApproval/DirectorMergeApprovalService.cs:346) يرفض اعتماد وجهة النقل عندما يكون أحدث صف أرشيف `OperationallyDeleted` أو `BackupExpiryVerified` (بينما [DirectorTrialDatasetResolver.cs:41-42](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/TrialMerge/DirectorTrialDatasetResolver.cs:41) يسمح بهما).
- **سيناريو الأثر:** بعد انقضاء مهلة الـ 90 يوماً وحذف الأرشيف، يعجز الخلف الذي يشترك لاحقاً عن فتح جيل جديد للمؤسسة وعن نقل عمله التجريبي إليها (`spec.md:156`، `V16`).
- **الإصلاح المقترح:** تعديل `IsBlockingArchive` لعدم اعتبار `OperationallyDeleted` و`BackupExpiryVerified` مانعاً بعد تجهيز الجيل الجديد، وتعديل `DirectorMergeApprovalService.TryResolveDestination` ليعامل الأرشيف المحذوف كوجهة `NewGeneration` عندما تكون المؤسسة مهيأة على جيل أحدث ونشط.
- **اختبار القبول:** اختبار V16 بعد الحذف: أرشيف في `OperationallyDeleted` + جيل جديد مهيأ للخلف المشترك ← يفتح المؤسسة بنجاح ويعتمد المالك الوجهة (`NewGeneration`) وينتقل عمل التجربة مرة واحدة بلا أخطاء.

#### P1-4. عدم حظر إنشاء/ترقية مدير محلي أو إعادة تعيين كلمة مروره في شاشة إدارة المستخدمين بالوضع الشخصي
- **الأدلة:**
  - [CalendarAndSettingsEndpoints.cs:547-606](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Endpoints/CalendarAndSettingsEndpoints.cs:547): `CreateUserAsync` و`SetUserRoleAsync` و`ResetUserPasswordAsync` لم تتضمن فحص `ISchoolSessionAssignmentValidator.GetModeAsync` لمنع إنشاء مدير محلي إضافي أو ترقية موظف إلى `directeur` أو إعادة تعيين كلمة مرور المدير في وضع `Personal`/`Frozen` (مطلوب في المرحلة 11 و`V15`).
- **سيناريو الأثر:** رغم أن [AuthEndpoints.cs:118](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Endpoints/AuthEndpoints.cs:118) و[SchoolSessionPolicy.cs:104-106](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/SchoolSessions/SchoolSessionPolicy.cs:104) تمنعان دخوله لاحقاً، يبقى إنشاء حسابات `directeur` محلية فاسدة أو تعيين كلمة مرور للمدير الشخصي ممكناً عبر API الإدارة بدلاً من رفضه صراحةً (403/409).
- **الإصلاح المقترح:** رفض إنشاء مستخدم بدور `directeur`، أو الترقية إلى `directeur`، أو إعادة تعيين كلمة مرور مستخدم مرتبط (`IsPersonallyManagedDirector`) عندما يكون وضع المؤسسة `Personal` أو `Frozen` (مع إبقاء الوضع `Legacy`/`Shadow` دون تغيير وحفظ حماية آخر مدير في `ADR 0004`).
- **اختبار القبول:** في مضيف اختبار لمدرسة في وضع `Personal`: استدعاء `POST /api/v1/admin/users` بدور `directeur`، وترقية `censeur` إلى `directeur`، وإعادة تعيين كلمة مرور المدير الشخصي ← تُرفض الثلاثة صراحةً (403) دون تعديل `public.users`.

#### P1-5. مسارات وشاشات ناقصة في الخادم ولوحة المالك وتطبيق Windows مقارنة بـ `contracts.md` والمرحلتين 10 و13
- **الأدلة:**
  - **الخادم والويب:**
    - لا يوجد `POST /api/v1/platform/recovery/{id}/decision` ولا قراءة لـ `director.recovery_requests` من دور المالك ([DirectorFeatureGrantMatrix.cs:122,140-167](D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/DirectorLicenses/Grants/DirectorFeatureGrantMatrix.cs:122))، فتبقى طلبات الاسترجاع اليدوي معلّقة بلا معالجة.
    - لا يوجد `POST /api/v1/platform/grants/{id}/decision` لإصدار المنح المؤقتة المعللة (`spec.md:59,175`، `contracts.md:101`)، و[DirectorFirstActivation.cs:28](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/LifecycleWorker/DirectorFirstActivation.cs:28) يقبل `Paid` فقط دون `Grant`.
    - لا يوجد تمييز لدور **المشغّل المفوّض بالقراءة** (`spec.md:23,93`، `V20`)؛ فـ [DirectorLicenseHost.cs:166-170](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/DirectorLicenseHost.cs:166) يسمح بالوصول لـ `/api/v1/platform/*` لجلسة المالك الوحيد فقط.
    - لوحة `/platform` ([index.html:138-162](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Web/index.html:138)) تفتقر لقوائم طلبات الانتقال ومراجعات التجربة (تتطلب لصق المعرّف UUID يدوياً) وواجهة إدارة الأرشيفات (`hold`/`release`/`claim`/`purge-plan`) والاسترجاع اليدوي.
  - **تطبيق Windows:** [DirectorLicensingHttpClient.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/DirectorLicensing/DirectorLicensingHttpClient.cs) و[DirectorLicensingViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/DirectorLicensing/DirectorLicensingViewModel.cs) لا تتضمنان استدعاءات أو شاشات لكل من: استرجاع الحساب (`recovery/*`)، تسجيل وإدارة الأجهزة الشخصية (`director/devices*` — لا يُسجَّل أي جهاز شخصي من التطبيق!)، إغلاق الحساب (`account/close*`)، قراءة `director/me` لعرض رصيد المدير وتاريخ انتهائه، ولا صفحة «حسابي» داخل التطبيق بعد الدخول (الرحلة محصورة في `LoginWindow` وبنصوص عربية مضمّنة فقط دون `ar/fr`).
- **سيناريو الأثر:** لا يستطيع المدير استرجاع حسابه أو إدارة أجهزته أو إغلاق حسابه أو طلب اشتراك من داخل التطبيق بعد الدخول، ولا يستطيع المالك معالجة الاسترجاع اليدوي أو إصدار منح تشغيلية أو استعراض طابور الانتقالات/الأرشيفات دون معرّفات جاهزة أو SQL.
- **الإصلاح المقترح:** استكمال مسارات المالك الناقصة وقوائمها (الاسترجاع اليدوي، المنح، قوائم الانتقالات/المراجعات/الأرشيفات، وتمييز دور القارئ المفوّض)، واستكمال عميل وواجهة Windows لصفحة «حسابي» (المعلومات/الرصيد، الاسترجاع، تسجيل/إلغاء الأجهزة بمفتاح محمي محلياً، الإغلاق، وموارد `ar/fr`).
- **اختبار القبول:** إتمام رحلة مدير كاملة من Windows تشمل التسجيل، تسجيل جهازين واستبدال ثالث بتحقق إضافي، الاسترجاع، طلب اشتراك من «حسابي»، واعتماد المالك لكل من الاسترجاع اليدوي والمنحة من `/platform`، مع اختبار منع القارئ المفوّض من `/api/v1/platform/beneficiaries` وقرارات المالك مع السماح له بـ `/summary` فقط.

---

### متوسط (P2)

#### P2-1. غياب أوامر التشغيل وأتمتة البيئة (CLI لـ 17B، تهيئة المالك، حوض التجربة، جدولة العامل)
- **الأدلة:**
  - [Pencil2.Migrator/Program.cs:41-56](D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Program.cs:41) يعرض فقط `director-grant-features` و`director-provision` و`director-discover` و`director-apply-schema`؛ لا أمر CLI لـ [DirectorLicensePostgresCutover.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/DirectorLicenses/Cutover/DirectorLicensePostgresCutover.cs) (17B) ولا لتهيئة `director.owner_accounts` ولا لتهيئة/تنظيف حوض التجربة (`ProvisionWorkspaceAsync`/`MarkWorkspaceCleanedAsync`).
  - مجلد [deploy/postgresql/](D:/Projects/dotnetschool/deploy/postgresql) لا يحتوي على ملف `systemd` لـ `--director-lifecycle run-once` ولا مرجع إعدادات للاتصالات الأربع و`PENCIL2_LIFECYCLE_CS`، كما أن [backup.sh:290](D:/Projects/dotnetschool/deploy/postgresql/scripts/backup.sh:290) لا يتحقق من وجود `openssl` قبل محاولة فحص توقيع الدليل الخارجي.
- **الإصلاح المقترح:** إضافة أوامر CLI محددة (`director-cutover`، `director-bootstrap-owner`، `director-trial-pool`) وتوثيق/تجهيز وحدة `systemd` لعامل دورة الحياة وفحص `openssl` في `backup.sh`.
- **اختبار القبول:** تشغيل تهيئة بيئة اختبار نظيفة كاملة بالأوامر فقط دون أي `INSERT` يدوي عبر `psql`.

#### P2-2. فجوات تغطية الاختبارات المتكاملة وغياب التحقق الحي
- **الأدلة:**
  - [HostTests.DirectorLicensing.cs:159-226](D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/HostTests.DirectorLicensing.cs:159) يحقن التجهيز والترخيص والقطع بـ SQL مباشر؛ و[HostTests.DirectorLicenseOperations.cs:67-70](D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/HostTests.DirectorLicenseOperations.cs:67) يستخدم `db.RegistryAdmin` بدل الأدوار المحدودة الأربع.
  - اختبارات `DirectorLicense*PostgresTests` تتخطى بـ `return;` عند غياب `PENCIL2_TEST_POSTGRES*_CS` إذا لم يُفعّل `PENCIL2_REQUIRE_POSTGRES_TESTS=1` (فلا يُعتد بتشغيلها بدون هذا القيد).
  - [flow-review.md:30-32](D:/Projects/dotnetschool/.scratch/director-personal-license/flow-review.md:30): SMTP اختُبر محلياً دون TLS، ولم تُختبر الطباعة المادية ولا عميلا Windows فعليان معاً ولا عميل إصدار قديم على مضيف حي، ولم تُنقل الملفات المرفقة على القرص في 12B ([SchoolWorkDataset.cs:18-32](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/TrialMerge/SchoolWorkDataset.cs:18)).
- **الإصلاح المقترح:** بناء اختبار رحلة شاملة بالأدوار المحدودة دون حقن SQL للمراحل البينية، وتنفيذ تجربة مختبرية حقيقية بعميلَي Windows ومكتبين وخادم SMTP يدعم STARTTLS.

#### P2-3. عدم انتقال `director.trials` إلى `ConversionPending` عند قبول الاشتراك، وعدم ربط `FirstSetupProgress` بحالة القطع
- **الأدلة:**
  - [SubscriptionRequestService.cs:518-525](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/SubscriptionRequests/SubscriptionRequestService.cs:518) لا يحدّث `director.trials.status` من `TrialActive` إلى `ConversionPending` عند قبول الاشتراك (ورغم أن [DirectorTrialSessions.cs:155-156](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/TrialAllocation/DirectorTrialSessions.cs:155) يوقف الوصول للتجربة فور وجود اشتراك سارٍ، تظل الحالة المخزنة `TrialActive` خلافاً لجدول `contracts.md:179`).
  - [FirstSetupProgressEndpoints.cs:145-200](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Invitations/FirstSetupProgressEndpoints.cs:145) لا يستعلم عن إبطال التكليف الشخصي مباشرة؛ يجب تأكيد إغلاقه بعد اكتمال الإعداد وبعد القطع ضمن V15.
- **الإصلاح المقترح:** تحديث `director.trials` إلى `ConversionPending` داخل معاملة قبول الاشتراك عند وجود تجربة `TrialActive`، وإغلاق `FirstSetupProgress` عند اكتمال الإعداد الأول أو قطع التكليف.
- **اختبار القبول:** قبول اشتراك أثناء `TrialActive` ينقل الصف إلى `ConversionPending` ويسمح بالمعاينة والدمج ويمنع الكتابة في التجربة؛ ومحاولة استدعاء `PUT /api/v1/auth/invitations/first-setup/progress` بعد القطع تُرفض (403).

---

## 3. مصفوفة تغطية الوحدات العشرين (01–18)

*(الاصطلاح: **مكتمل** = الشيفرة والربط والاختبار المحلي متوافقة مع العقد دون ثغرة جوهرية؛ **جزئي** = شيفرة واختبارات موجودة لكن بها نقص ربط أو عقد؛ **غائب** = غير منفذ؛ **غير متحقق** = لم يُثبت في البيئة التشغيلية/الإنتاجية).*

| الوحدة | الحالة | التقييم المختصر والأدلة |
|---|---|---|
| **01** خط البداية والحماية | **جزئي / غير متحقق إنتاجياً** | ADR 0005 واختبارات V01/V24 وتعطيل افتراضي سليم؛ لكن تقرير تكافؤ الإنتاج والاستعادة المعزولة غائب (`غير متحقق`). |
| **02** سجل الهوية والطلبات وترحيل 0011 | **مكتمل (شيفرة)** | [00-core.sql](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Schema/00-core.sql)، [DirectorLicenseRegistrySchema.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/DirectorLicenseRegistrySchema.cs)، [0011](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261215100000_0011_DirectorLicenseSessionBinding.cs)، ومنح الأدوار الأربع في [DirectorFeatureGrantMatrix.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/DirectorLicenses/Grants/DirectorFeatureGrantMatrix.cs). (ملاحظة: جدول `office_binding_suspensions` غير مستهلك بعد). |
| **17A** اكتشاف البيانات والمحاكاة | **جزئي / غير متحقق إنتاجياً** | أمر `director-discover` والمنطق القرائي مكتملان محلياً؛ البوابة اليدوية على نسخة إنتاج معزولة غير منفذة. |
| **03** هوية المدير والاسترجاع والأجهزة | **جزئي** | مسارات الخادم وSMTP المحلي والقيود قوية؛ لكن لا يوجد قرار مالك للاسترجاع اليدوي، ولا واجهة Windows للأجهزة/الاسترجاع/الإغلاق، وإشعارات outbox للأمان تُلغى صمتاً (P1-1, P1-5). |
| **04** مالك المنصة والتحقق الإضافي | **مكتمل (شيفرة)** | مصادقة TOTP مع منع إعادة الاستعمال، تحديات قرار أحادية مرتبطة بالمدخلات والإصدار، استرداد احتياطي، وCSRF/Origin في [OwnerAuthSessions.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/OwnerAuth/OwnerAuthSessions.cs). ينقصه أداة CLI لتهيئة حساب المالك الأول (P2-1). |
| **05** اقتراح هوية المؤسسة من الملفات | **مكتمل** | [SchoolIdentityFileInspector.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/ImportCenter/SchoolProfiles/SchoolIdentityFileInspector.cs) محلي بالكامل، يحترم ترويسات `ListEleve` و`ACTIVITE/CD_ETAB` ويتجاهل `CD_LAST_ETAB` و`R_CentreForm` ويكشف التعارض دون رفع ملفات. |
| **06** طلبات المؤسسات والمراجعة | **مكتمل (شيفرة)** | [SchoolRequestService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/SchoolRequests/SchoolRequestService.cs) يمنع التكرار والتنافس ويفرّق بين `NewSchool` و`AwaitingHandover` ويقيّد الحصص. (ينقصه قائمة طلبات المدير `GET /api/v1/director/school-requests`). |
| **07** التجهيز ودعوة أول مدير | **جزئي** | `director-provision` و`DirectorInvitationRedeemer` و`DirectorFirstActivation` تعمل لمدرسة جديدة مجهزة سلفاً وبترخيص `Paid` فقط؛ لا دعم للإنشاء الآلي لقواعد المدارس، ولا لتفعيل مدرسة جديدة بـ `Grant`، ولا لمسار تسليم مؤسسة قائمة (P0-1, P1-5). |
| **08** محرك الترخيص والتقويم والكتابة | **جزئي** | [DirectorEntitlementEvaluator.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Entitlements/DirectorEntitlementEvaluator.cs) و[DirectorCalendar.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Entitlements/DirectorCalendar.cs) و[SubscriptionWritePolicy.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs) ممتازة للمدارس؛ لكنها لا تحكم خانات `Trial` فتسقط إلى `Legacy` (P0-3). |
| **09** طلبات الاشتراك والإشعارات | **جزئي** | [SubscriptionRequestService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/SubscriptionRequests/SubscriptionRequestService.cs) متين ومعاملاتي وأحادي المالك؛ لكن إشعارات قراراته في `outbox` تُلغى صمتاً (P1-1)، والمنح المؤقتة `grants` غائبة (P1-5)، و`ConversionPending` لا يُضبط تلقائياً (P2-3). |
| **10** واجهة مالك المنصة على الويب | **جزئي** | `/platform` عربية RTL مستقلة عن `/monitor` لقوائم المؤسسات والاشتراكات واعتماد النقل؛ لكن الانتقالات ومراجعات التجربة بلا قوائم، وواجهات الأرشيف والاسترجاع اليدوي والمنح غائبة، ودور القارئ المفوّض غائب (P1-5). |
| **11** جلسة المدرسة وإغلاق الدخول القديم | **جزئي** | ربط الجلسة بالتكليف وقطع البث الحي ومنع الدخول المحلي و`bind-directeur` تعمل جيداً؛ لكن إدارة المستخدمين لم تمنع إنشاء/ترقية مدير محلي أو ضبط كلمة مروره في `Personal` (P1-4)، و`IsBlockingArchive` يحجب الفتح بعد حذف الأرشيف (P1-3)، و`FirstSetupProgress` لم يُقيّد بعد القطع (P2-3). |
| **12A** مساحة التجربة المعزولة | **جزئي** | العزل المعماري وحجز الحوض قويان؛ لكن الربط يتعثر في: اشتراط `registry.tenant_subscriptions` المزيف (P0-3)، تعطّل إعادة الفتح عند إضافة موظف (P0-3)، إحالة الخلف لـ `TrialReview` بسبب تجربة سلفه (P1-2)، ورفض Windows فتحها على حاسوب مكتب (P1-2). |
| **14** مغادرة المدير وتعليق المكاتب | **جزئي** | القطع بالوقت ومراحل النقل القابلة للاستئناف وقطع البث ممتازة؛ لكن `SuspendOfficesAsync` لا يعلّق `public.users` ولا يكتب في `office_binding_suspensions` ويهمل روابط مديرين سابقين، ومسار إعادة الاعتماد غائب (P0-2). |
| **15** الأرشفة والاستلام والحذف والاستعادة | **جزئي (فجوة حرجة)** | آلة الحالات موجودة كخدمة؛ لكن العامل لا يختم الأرشيف (`Archiving` عالقة للأبد) ولا يستعيد ولا يحذف، ولا يوجد تنفيذ لـ `ExternalProof`/`PurgeExecutor`، وحاجز الاستعادة والدليل الخارجي منفصلان عن التشغيل و`backup.sh` (P0-1, P0-4). |
| **12B** نقل عمل التجربة واعتماد الوجهة | **جزئي** | [SchoolWorkDataset.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/TrialMerge/SchoolWorkDataset.cs) و[DirectorMergeApprovalService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/MergeApproval/DirectorMergeApprovalService.cs) وواجهة المعاينة في Windows تعمل على الجداول الفعلية؛ لكنها تحجب اعتماد الوجهة بعد حذف الأرشيف (P1-3) ولا تنقل الملفات المرفقة على القرص. |
| **13** تطبيق Windows | **جزئي** | فصل الدخول، فحص ملفات الهوية، الاشتراكات، الدعوة، النقل، معاينة دمج التجربة، وحاجز الوثائق منفذة؛ لكن تنقصها شاشات الاسترجاع والأجهزة الشخصية وإغلاق الحساب و`director/me` وإعادة اعتماد المكاتب وصفحة «حسابي» داخل التطبيق وموارد `ar/fr`، وتمنع التجربة على جهاز مرتبط (P1-2, P1-5). |
| **16** صفحة المؤسسات المستفيدة | **جزئي** | [BeneficiariesQueryService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Beneficiaries/BeneficiariesQueryService.cs) وواجهة `/platform/beneficiaries` تقرآن من السجل فقط بقواعد عد دقيقة؛ لكن دور المشغّل المفوّض بالقراءة غير مميّز في المصادقة (P1-5). |
| **17B** تحويل مصدر الرصيد | **جزئي** | منطق التحويل وحراس SQL (`17-guards.sql`) لمنع الكتابة القديمة ممتازان ومختبران؛ لكن بلا أمر CLI في `Pencil2.Migrator` ولا تشغيل على لقطة حقيقية (P2-1). |
| **18** القبول الشامل والرجوع | **جزئي / غير متحقق** | توجد اختبارات محلية قيمة (371 في الجولة الثانية)، لكن رحلات المضيف تحقن خطوات بـ SQL، ولم تُجرَ تجربة عميلين فعليين أو مكتبين أو SMTP خارجي أو طباعة مادية أو رجوع فعلي متكامل (P2-2). |

---

## 4. مصفوفة حالات القبول V01–V31

| الرمز | الحالة | الدليل والسبب المختصر |
|---|---|---|
| **V01** | **جزئي** | إقلاع أحادي/متعدد وتعطيل افتراضي وفشل آمن مثبتة؛ مقارنة إصدار/مخطط الإنتاج **غير متحققة**. |
| **V02** | **مكتمل (محلي)** | إعادة الترحيل، عزل قارئ التوجيه، ومنع `UPDATE/DELETE/TRUNCATE` على السجلات مُثبتة في PostgreSQL 19. |
| **V03** | **مكتمل (محلي)** | الدخول الشخصي لا يلمس قاعدة مدرسة ويعزل الموارد حسب المالك. |
| **V04** | **جزئي** | الاسترجاع وإبطال الجلسات وحدّ الجهازين مثبتة على الخادم فقط؛ **غائب** في عميل Windows، وتجربة الخلف على جهاز السلف المرتبط مرفوضة في Windows (P1-2, P1-5). |
| **V05** | **مكتمل (شيفرة)** | مالك واحد يؤكد الاشتراك/الرفض/الاستكمال بتحقق حديث دون مشغّل ثانٍ مع رفض الدعم والمدير. |
| **V06** | **مكتمل (محلي)** | رفض إعادة استعمال الإثبات أو التبديل أو الرمز الزمني حتى بعد إعادة التشغيل، مع إبقاء `PlatformDualControlService` للقديم. |
| **V07** | **مكتمل (محلي)** | قارئ `ListEleve` و`RH` وتجريد «إقليم» وتجاهل `CD_LAST_ETAB`/`R_CentreForm` مثبتة باختبارات `SchoolIdentityFileInspector`. |
| **V08** | **مكتمل (محلي)** | كشف تعارض الرموز/الأوراق ومنع الربط الصامت لملفين بلا مفتاح مشترك. |
| **V09** | **مكتمل (محلي)** | منع قاعدتين لرمز واحد، توجيه القائمة لـ `AwaitingHandover`، وعدم منح رصيد بمجرد قبول الطلب. |
| **V10** | **مكتمل (محلي)** | استئناف التجهيز، رفض الاستهلاك الثاني والهوية المغايرة، وركن `WaitingForCredential` عند غياب الاعتماد. |
| **V11** | **جزئي** | بدء التجربة مرة واحدة لـ 720 ساعة مثبت على الخدمة؛ لكنه على المضيف المتكامل يعتمد على اشتراك `Legacy` مصطنع وينهار عند إعادة الفتح مع موظف مضاف (P0-3). |
| **V12** | **مكتمل (محلي)** | 29 فبراير، التجديد المبكر/المتأخر، رفض التجديد لا يلغي القائم، التعليق التشغيلي يتقدم، وروابط المكاتب مصنفة ككتابة محجوبة في القراءة فقط. |
| **V13** | **مكتمل (محلي)** | الاستكمال، التزامن، إعادة المحاولة بنفس العملية، وعزل الملاحظة الداخلية بعد إعادة التشغيل. |
| **V14** | **جزئي** | واجهة المالك مختبرة بـ Node على محاكاة متصفح وWindows بالمنطق؛ تفتقر لقوائم الانتقال/المراجعة/الأرشيف واختبار حي شامل بين الواجهتين (P1-5). |
| **V15** | **جزئي** | القطع وإغلاق البث الحي خلال الثواني ومنع الدخول المحلي و`bind-directeur` وحاجز حفظ المستند تعمل؛ لكن منع إنشاء/ترقية/ضبط كلمة مرور مدير محلي في الإدارة وربط `FirstSetupProgress` غير منفذين، ولم تُختبر الطباعة المادية (P1-4, P2-3). |
| **V16** | **جزئي** | عزل مساحة التجربة ومعاينة/تثبيت النقل دون استبدال يعملان؛ لكن تجربة الخلف تُعاق عند سبق تجربة السلف أو على جهاز مرتبط، وما بعد حذف الأرشيف محجوب (P1-2, P1-3). |
| **V17** | **جزئي (فجوة حرجة)** | قطع المصدر دون خلف وفشل الوجهة وحفظ الرصيد تعمل؛ لكن استلام مؤسسة قائمة وإعادة اعتماد مكتب واحد وتعليق `public.users` غائبة (P0-1, P0-2). |
| **V18** | **جزئي** | حجز الأرشيف قبل المهلة بثانية ورفضه عندها وبعدها وتعليق الدفع غير المحسوم مثبتة في اختبار الخدمة؛ لكن العامل لا يختم الأرشيف أصلاً ليصل لـ `Sealed` ولا ينفّذ الاستعادة (P0-1). |
| **V19** | **جزئي** | محاكاة التخطيط ومنطق منع إحياء الجيل المحذوف في الخدمة ومكتبة `RestoreGate` موجودة؛ لكن لا منفّذ حذف ولا ربط تشغيلي بين الدليل الخارجي والاستعادة (P0-1, P0-4). |
| **V20** | **جزئي** | قواعد العد والمرشحات والسبعة أيام وبقاء السجل بعد الحذف مثبتة دون فتح مدارس؛ لكن دور المشغّل المفوّض بالقراءة غير مميّز عن المالك (P1-5). |
| **V21** | **مكتمل (مكتبة) / جزئي تشغيلياً** | التحويل ومنع التكرار وحراس منع الكتابة القديمة (`17-guards.sql`) مثبتة على PostgreSQL 19؛ لكن بلا CLI في `Migrator` (P2-1). |
| **V22** | **غير متحقق بالكامل** | اختبارات منع إعادة الفتح ومقاومة الرجوع موجودة كوحدات، لكن لم يُختبر عميل إصدار قديم فعلي ولا إجراء رجوع متكامل بعد انتقال حي مع سجل الإلغاءات (P0-4, P2-2). |
| **V23** | **جزئي** | تخطيط العتبات وحجز الصفوف وإلغاء التنبيهات القديمة تعمل لعتبات الترخيص/الأرشيف؛ لكن إشعارات القرارات تُلغى صمتاً في `outbox` والأرشيف ينبّه مستفيداً واحداً فقط، وSMTP غير مختبر خارجياً (P1-1). |
| **V24** | **جزئي / غير متحقق إنتاجياً** | محاكاة 17A للقراءة فقط وبصمة اللقطة مثبتتان اصطناعياً؛ بوابة المسؤول اليدوية على نسخة إنتاج معزولة غائبة. |
| **V25** | **مكتمل (محلي)** | `Legacy -> Shadow -> Personal` وتصنيف مسارات الكتابة بما فيها `OfficeBindingEndpoints` ومنع المسار غير المصنف مثبتة. |
| **V26** | **جزئي** | الحصص، الاسترداد الاحتياطي للمالك، ومنع إغلاق حساب مرتبط بتكليف تعمل على الخادم؛ لكن قرار المالك للاسترجاع اليدوي وواجهة Windows للاسترجاع والإغلاق غائبة (P1-5). |
| **V27** | **جزئي** | ربط التحدي بالمورد والإصدار والفعل والمدخلات مثبت للمالك؛ لكن اختبار رفض هوية «القارئ المفوّض» على قرارات المالك غير ممكن لعدم وجود هوية قارئ مستقلة (P1-5). |
| **V28** | **جزئي** | سباق آخر خانة تجربة وعدم بدء العدّ عند فشل التوجيه مثبتان؛ لكن الفتح يعتمد على اشتراك `Legacy` مصطنع وإعادة الفتح تنكسر عند وجود موظف (P0-3). |
| **V29** | **مكتمل (محلي)** | [DirectorCalendar.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/DirectorLicensing/Entitlements/DirectorCalendar.cs) يطبّق `Africa/Casablanca` وفجوة/تكرار الساعة و29 فبراير والمنتصف النهاري مع إبقاء التجربة والأرشفة بالساعات. |
| **V30** | **جزئي** | حاجز المهام الخلفية والقطع بالوقت مع توقف العامل وتعطل السجل وإغلاق البث مثبتة في اختبارات الخدمة والمضيف؛ لم تُختبر طباعة مادية فعلية وقت القطع ولا إغلاق فوري لمعاينة مفتوحة قبل نقر الحفظ. |
| **V31** | **جزئي** | حالات `Hold` و`PurgeOverdue` ومكتبة `RestoreGate` وسكربت `backup.sh` موجودة منفردة؛ لكن الدليل الخارجي لا يُنتج ولا يُربط تشغيلياً بالعامل أو بالاستعادة (P0-1, P0-4). |

---

## 5. حدود المراجعة

1. **مراجعة ساكنة للشيفرة والوثائق فقط:** لم نُشغّل `dotnet test` أو مثيل PostgreSQL 19 أو متصفحاً أو خادم SMTP، ولم نعدل أي ملف أو التزام، استجابةً لقيود التكليف؛ وبالتالي فإن أعداد النجاح المسجّلة في [local-results.json](D:/Projects/dotnetschool/.scratch/director-personal-license/local-results.json) و[flow-results.json](D:/Projects/dotnetschool/.scratch/director-personal-license/flow-results.json) أُخذت كأدلة مساعدة منقولة مع التحقق المباشر من محتوى ملفات الاختبار نفسها لكشف مواضع الحقن الاصطناعي والتخطّي المشروط.
2. **انعدام الرؤية لبيئة الإنتاج (`https://nibras.flashhub.net/`):** لم يُفحص إصدار PostgreSQL أو المخطط المطبق فعلياً أو إعدادات الخادم أو البريد أو النسخ الاحتياطي على الإنتاج؛ تبقى جميع متطلبات بوابة 17A اليدوية وتكافؤ الإنتاج في حالة **غير متحقق** إلى حين تقديم تقرير مسؤول مخوّل من بيئة معزولة.
3. **القرارات التنظيمية والقانونية المفتوحة (`spec.md` §10):** تظل سياسات مدة النسخ الاحتياطي (30 يوماً)، وحدّ المؤسسة الواحدة والجهازين، وبصمة العتاد، والامتثال للقانون 09-08 عند إغلاق الحساب، وقناة إثبات التكليف خارج صلاحية المراجعة البرمجية وتحتاج اعتماداً قبل الإطلاق.
