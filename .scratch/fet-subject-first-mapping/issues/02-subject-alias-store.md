# 02 — مستودع أسماء المواد البديلة `ISubjectAliasStore`

Status: ready-for-agent
Spec: ../spec.md §3.2
Blocked by: —

## المطلوب
- `Pencil2.Application/ImportCenter/Fet/ISubjectAliasStore.cs`، وفيه
  `ListByCycleAsync` و`UpsertAsync`.
- `Pencil2.Infrastructure/Repositories/EfSubjectAliasStore.cs` على
  `Pencil2DbContext.SubjectAliases` (الجدول موجود، ولا يلزم ترحيل).
- `NormalizedAlias = LookupNormalizer.Normalize(RawAlias)`، و`Source = "manual:fet"`.
- Upsert على المفتاح الفريد `(cycle_code, normalized_alias)`: إذا وُجد السطر يُحدَّث
  `SubjectCode`.
- التسجيل في `AppComposition`.

## معايير القبول
- اختبارات تكامل: إدراج، تحديث، عزل حسب السلك.
