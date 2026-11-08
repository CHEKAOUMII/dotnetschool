# 02 — فصل سنة الجلسة عن هوية المؤسسة والإعدادات

Status: ready-for-agent
Type: task
Blocked by: 01

## التنفيذ

- تهيئة كل دور تبدأ بالسنة الحالية دون تبنّي سنة هوية المؤسسة أو حفظ بديل.
- اجعل قراءة سنة الجلسة مستقرة، وأزل مسارات حفظها للمسؤول وتبنّي تغيّر
  `school_identity` ضمن القراءة. احفظ التحقق والإشعار وخطافات التفعيل.
- أوقف تغيير سنة الجلسة من `SchoolIdentityViewModel.SaveAsync`، وأزل/حوّل
  حقل السنة القابل للتحرير إلى عرض مناسب؛ حفظ الهوية يحفظ القيمة القديمة
  للتوافق ولا يجعلها مصدرًا للسنة الحالية.
- احفظ صلاحيات السلك. التبديل الملغى أو هدف السلك غير المسموح لا يترك
  سياقًا تغير جزئيًا. لا تضف مخزن حالة موازٍ أو تعيد تسمية سجل تاريخي.

## القبول

- اختبار أدوار متعدد يثبت session-only switch، وقراءة مستقرة بعد تغيير الهوية.
- حفظ الهوية لا يغير اختيار الجلسة، ولا تُضعف اختبارات الصلاحيات.
- خطافات التفعيل تكتمل قبل إشعار السنة، وإلغاء التبديل يحفظ المسودة.

## Comments

تُراجع توقعات الاختبارات القديمة التي كانت تطلب حفظ سنة المسؤول أو تغييرها
من الإعدادات؛ التغيير السلوكي هنا مقصود ومصرّح.

## Implementation

- **Session Starts Current**: `AppSession.InitializeAfterLoginAsync` sets `ActiveSchoolYear` strictly from date-derived calendar year, completely isolated from `SchoolIdentity.SchoolYear`.
- **Top-Bar Only Session Switch**: `ShellViewModel.SwitchSchoolYearAsync` modifies only the session selection across all roles; it never persists to `SchoolIdentity` store (`SaveCalls == 0`).
- **Dead Pieces Removed**: Removed unused `_identityStoreFactory`, `IdentityStore` property, `_schoolYearRevision` counter, and private `IsValidSchoolYear` from `AppSession` while preserving the public constructor parameter for zero DI churn.
- **Settings Isolation**: `SchoolIdentityViewModel.SaveAsync` preserves stored year for backward compatibility and never overrides session year. `SchoolIdentityView.xaml` binds `SchoolYear` read-only (`OneWay`).
- **Parent regression review**: Settings preserve the latest stored year exactly, including blank values, even if it changed after loading the page. Login calendar-read failures still propagate. `ContextChanged` invalidates pending imports before a year switch awaits calendar refresh.
- **Verification**: `AppSessionTests`, `SchoolIdentityViewModelTests`, and `ShellViewModelTests` verify session-only switching, read stability, and zero identity persistence on confirmed switch.
