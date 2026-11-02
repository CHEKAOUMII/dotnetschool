# 03 — `FetSubjectResolver` (دالة نقية)

Status: ready-for-agent
Spec: ../spec.md §4
Blocked by: 09

## المطلوب
تنفيذ `Resolve(rawName, rawCode, aliases)`، وهي تعيد `FetSubjectResolution`
(`SubjectCode` و`MatchStatus` و`SuggestedCode` و`Method`)، بالترتيب:
رمز رقمي (K5) ← اسم بديل ← `MassarSubjectAliases.ResolveCode` ← بعد إزالة اللاحقة
الرقمية ← اقتراح تقريبي ← `unmatched`.

## معايير القبول
- `FetSubjectResolverTests` تغطي كل فرع، بما فيها «علوم 4» و«رياضيات6»
  و«EDUCATION PLASTIQUES».
- الاقتراح لا يملأ `SubjectCode` أبداً.
