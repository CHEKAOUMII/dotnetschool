# 05 — الاستيراد: وثيقة نسخة 3 مع مطابقة المواد

Status: ready-for-agent
Spec: ../spec.md §3.3، §8
Blocked by: 03

## المطلوب
- `FetTimetableCommitter`: تحميل `subject_aliases` للسلك، وحل كل مادة بـ
  `FetSubjectResolver`، وكتابة `subjectMetaBySource` و`unresolvedSubjectSources`،
  وإضافة `SubjectCode` إلى `FetTimetableLesson`، و`Version = 3`.
- `FetTimetableValidator`: تحذير `FET_SUBJECT_UNMATCHED` مرة واحدة لكل مادة
  غير مطابقة.
- `FetTeacherMappingService.ValidateSavedDocument` يقبل النسختين 2 و3.

## معايير القبول
- اختبارات الاستيراد الحالية ناجحة، مع اختبارات جديدة للحقول الجديدة.
- حجم الوثيقة يبقى أقل من `MaxJsonBytes` لملف حقيقي.
