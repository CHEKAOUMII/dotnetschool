# 06 — مرشحو الأستاذ حسب رمز المادة

Status: ready-for-agent
Spec: ../spec.md §5
Blocked by: 04, 09

## المطلوب
- `CandidateBuilder`: المقارنة بالرمز، والمجموعات `automatic` و`suggested`
  و`same-subject` و`unclassified` و`other`.
- مادة الأستاذ تُحسب بـ `MassarSubjectAliases.ResolveCode(SpecialtySubject ?? Subject)`.
- `FetUnresolvedTeacher.SubjectOptions` مرتبة حسب عدد الحصص، و
  `FetTeacherCandidate.SubjectCode` و`Score`.
- الاختيار الأولي (درجة ≥ 0.85 وفارق ≥ 0.15) يُعاد في حقل
  `PreselectedTeacherId` دون حفظ.
- الأسماء المؤقتة (اسم مادة + رقم): تُستنتج المادة، ولا يُقترح أستاذ.

## معايير القبول
- اختبارات لكل مجموعة، وللاختيار الأولي، وللأسماء المؤقتة، ولأستاذ بمادة غير مصنفة.
- `FetTeacherResolver.Resolve` لا يتغير سلوكه (لا مطابقة تقريبية).
