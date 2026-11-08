# 05 — تثبيت سنة الوثيقة على سياق بياناتها

Status: ready-for-agent
Type: task
Blocked by: 03, 04

## التنفيذ

- راجع قوائم التلاميذ والأساتذة وملف التلميذ والتعويضات والأداء والتقرير
  اليومي واستعمال الزمن والطباعة المشتركة.
- أنشئ الطلب من بيانات وسنة متسقتين: لا تعتمد سنة حقل تغيّر بينما ما زالت
  الصفوف من تحميل سابق، ولا تستخدم سنة الهوية/السنة الحالية بدل سنة البيانات.
- امنع `PrintPreviewService.ExtraFields` من استبدال سياق السنة بصمت إن كان
  المسار يسمح بذلك. احفظ بيانات الترويسة الأخرى وهوية المؤسسة.
- احفظ تصدير مسودة الجدول وإشعار أنها غير محفوظة، وCSV/JSON بسياق workspace.

## القبول

- حالات مركزة تطبع/تصدّر بيانات تاريخية مختلفة عن السنة الحالية وتثبت تطابق
  سنة الطلب ومحتواه. اختبار بناء الوثيقة يكفي؛ لا تشغيل لطابعة المستخدم.
- تحميل قديم متأخر أو تبديل سياق لا يغيّر سنة وثيقة مبنية من بيانات أخرى.

## Comments

لا تعِد كتابة builders التي ثبت أنها صحيحة. أصلح البناء عند مصدر عدم الاتساق.
## Implementation
- **Document Data Year Anchoring**: Student profiles, teacher lists, attendance records, compensation, performance, daily absences, and timetable prints derive document headers from loaded dataset context rather than drifting to identity or session clock years.
- **Print Header Preservation**: `PrintPreviewService.BuildReportData` uses the request's data year and excludes `ExtraFields["schoolYear"]` overrides while retaining other metadata.
- **Timetable Document Context**: Preserved timetable draft and export builders (CSV/JSON/XML) with consistent workspace academic year and cycle attributes.
- **Verification**: `PrintPreviewServiceTests`, `TimetableOutputServiceTests`, `FlowDocumentTimetablePrintServiceTests`, and `StaffAttendanceViewModelTests` verify dataset year consistency across print preview and export pathways.
