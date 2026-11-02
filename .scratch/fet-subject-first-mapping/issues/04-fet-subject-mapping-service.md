# 04 — `FetSubjectMappingService`

Status: ready-for-agent
Spec: ../spec.md §3.3، §8
Blocked by: 02, 03, 05

## المطلوب
- `GetAllAsync()`: كل مواد الوثيقة مع الحالة وعدد الحصص والأساتذة والاقتراح،
  وقائمة المواد الرسمية مقسمة إلى «يدرّسها أساتذة المؤسسة» و«الباقي».
- `SaveAsync(IReadOnlyList<(string SourceName, string SubjectCode)>)` داخل
  `IUnitOfWork`، وهي:
  - تُحدّث `subject_aliases` عبر `ISubjectAliasStore.UpsertAsync`.
  - تُحدّث `subjectMetaBySource` و`unresolvedSubjectSources` و`SubjectCode` في كل حصة.
  - تسجّل في `IImportLifecycleAuditSink`.
- الصلاحيات وقاعدة السنة المغلقة كما في `FetTeacherMappingService`.
- قراءة وثيقة نسخة 2: تُحسب البيانات عند الطلب، ويُرفع الإصدار إلى 3 عند الحفظ.

## معايير القبول
- `FetSubjectMappingServiceTests` (حفظ، صلاحيات، سنة مغلقة، نسخة 2، رمز غير موجود
  في الكتالوج يُرفض).
