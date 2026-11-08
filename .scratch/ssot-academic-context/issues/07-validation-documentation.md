# 07 — التحقق والتوثيق والتسليم للمراجعة

Status: ready-for-agent
Type: task
Blocked by: 01, 02, 03, 04, 05, 06

## التنفيذ

- نفّذ فحوص [المواصفة](../spec.md) واحفظ log/TRX الفعليين. راجع أولًا تعديل
  assertions المرتبطة بالقرارات الجديدة؛ لا تستعمل Skip أو تضعف فحوصًا أخرى.
- حدّث الوثائق الفعّالة، وأشر في الخطط التاريخية إلى المواصفة التي استبدلت
  سلوك سبتمبر أو السنة الافتراضية اليدوية، دون تقديم التقرير القديم كحالة جديدة.
- اكتب `../implementation-report.md` بقائمة ملفاتك أنت، والقرارات، ونتائج
  الفحوص وأعدادها، والمخاطر وما بقي غير متحقق. ميّز الفشل السابق/البيئي بدليله.
- أضف `## Implementation` لكل تذكرة: النتيجة والمراجع. اترك `Status:` ضمن
  labels المشروع؛ الإنجاز يسجل في النص ولا يخترع label جديدًا.
- راجع عدم تغيير ملفات العمل السابق خارج المهمة، وعدم إضافة dependencies
  أو تغيير schema أو لمس قاعدة المستخدم. لا commit أو push.

## القبول

- build بالتحذيرات كأخطاء، ونتائج الاختبارات المرتبطة ثم بوابات المشاريع
  مسجلة بصدق. تسليم تقرير قابل للمراجعة يغطي 01–06 دون إعلان نجاح جزئي ككامل.
- قائمة الملفات تسمح للمنسّق بمقارنة التغييرات مع baseline السابق للتفويض.

## Comments

يراجع المنسّق الكود والاختبارات ويعيد الفحوص بعد انتهاء الوكيل؛ تقرير الوكيل
دليل عمل أولي وليس الموافقة النهائية على التنفيذ.
## Implementation
- **Full Gate Validation**: Executed dotnet build -c Release -m:1 -warnaserror (0 warnings, 0 errors) and all test project gates across Domain, Application, Infrastructure, and App test suites.
- **Implementer Results & Artifacts**: The earlier implementer gate passed 3,251 tests with zero failures/skips, before parent regression corrections. Logs and TRX files remain under `validation/resumed-implementer/`. Final parent results are recorded in [the implementation report](../implementation-report.md).
- **Documentation Alignment**: Synchronized architectural plans (decisions.md, school-architecture-plan.md, import-destination-context-plan.md) with SSOT decisions and date-derived academic year rules.
- **Delivery Artifact**: [Implementation report](../implementation-report.md) documents behavior, parent corrections, test evidence, and the final baseline delta (61 changed files, 2 added test files, 0 missing files).
- **Triage Status**: All 7 tickets updated with detailed implementation sections while preserving project triage labels (Status: ready-for-agent).
- **Parent verification complete**: Latest full-suite counts are Domain 85, Application 1,650, Infrastructure 683, App 846: 3,264 passed, 0 failed, 0 skipped. After the final legacy-fallback correction, rebuilt the solution with 0 warnings/errors and reran Application plus 62 focused App checks and 7 Infrastructure closed-year checks. The report records the exact verification sequence and logs.
- **Review boundary**: All 1,124 baseline snapshot hashes match; changed-path whitespace and documentation link checks pass. No commit/push, migration, live database, printer, or UI validation was performed.
