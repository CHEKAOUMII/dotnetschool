# تقرير إنجاز المسار C: التخزين واختبارات التكامل (Persistence & Infrastructure Integration Report)

**تاريخ الإنجاز**: 2026-11-08  
**المنفّذ**: المسار C (Lane C - antipadar35 / Gemini 3.8 Flash / thinking_level=high)  
**مجال المسؤولية**: `EfStaffAttendanceRepository.cs`، `EfCompensationRepository.cs`، واختبارات التكامل في `Pencil2.Infrastructure.Tests`.

---

## 1. الأعمال المنجزة في كود التخزين (Persistence Implementation)

### أ. مستودع حضور وغياب الأساتذة (`EfStaffAttendanceRepository.cs`)
1. **استعلام السجل بالمعرف (`FindByIdAsync`)**:
   - البحث عن السجل الحي حصراً واستبعاد السجلات المحذوفة منطقياً (`!r.DeletedAt.HasValue`).
2. **إضافة الدفعة الذرية ومنع التداخل (`SaveBatchAsync` & `FindConflict`)**:
   - تنفيذ العملية داخل معاملة ذرية متوافقة مع وحدة العمل المحيطة (`_db.HasActiveUnit`).
   - كشف تداخل اليوم الكامل `FullDay` مع نصف اليوم `Morning` أو `Afternoon`.
   - السماح بنصفي يوم مستقلين (`Morning` + `Afternoon`) لنفس الأستاذ في نفس اليوم.
   - كشف التكرار والتداخل داخل الدفعة نفسها (Intra-batch duplicates) بأي ترتيب للمدخلات (`[FullDay, Morning]` أو `[Afternoon, FullDay]`)، والإبلاغ عن التكرار مع ربطه بمعرف السجل المحفوظ.
   - مطابقة هوية الأستاذ بالمعرف `TeacherId` إذا توفر، أو بالاسم المجرّد `TeacherName` في حالة السجلات القديمة المستوردة بدون معرف، دون الخلط بين أستاذين مختلفين لهما نفس الاسم ولكن بمعرفين مختلفين.
   - استبعاد السجلات المحذوفة منطقياً من فحوصات التعارض.
3. **تعديل السجل والتحقق من الوجود وسنة البيانات (`UpdateAsync`)**:
   - التحقق من وجود السجل وعدم كونه محذوفاً منطقياً، ورمي `BusinessRuleException("لم يتم العثور على السجل")` إذا كان مفقوداً.
   - التحقق من تبعية السجل للسنة الدراسية المحددة، ومنع تعديل سجل تابع لسنة أخرى برمي `BusinessRuleException("السجل غير تابع للسنة الدراسية المحددة")`.
   - فحص التعارض مع استثناء السجل المعدّل نفسه (`candidate.Id != record.Id`) مما يسمح بتعديل الملاحظات أو المدة أو السبب دون تعارض ذاتي.
   - منع تعديل السجل ليصطدم مع سجل آخر لنفس اليوم برمي `BusinessRuleException("يوجد تعارض مع سجل غياب أو تأخر آخر لنفس اليوم")`.
   - تنفيذ التعديل داخل معاملة ذرية.
4. **الحذف المنطقي والتدقيق (`DeleteAsync`)**:
   - ضبط `DeletedAt` بالوقت الفعلي من `TimeProvider` (`_clock.GetUtcNow().DateTime`) والحفظ الفعلي دون تنفيذ SQL DELETE صلب.
   - التعامل الذري داخل المعاملة.

### ب. مستودع الحصص التعويضية (`EfCompensationRepository.cs`)
1. **استعلام الحصص التعويضية للأستاذ والتاريخ (`GetSessionsForTeacherAndDateAsync`)**:
   - جلب جميع الحصص التعويضية الحية (`!c.DeletedAt.HasValue`) للأستاذ والتاريخ والسنة المحددة.
   - **عدم تطبيق حد الـ 60 يوماً**: استرجاع الحصص المكتملة حتى لو كانت قديمة جداً (أكثر من 60 يوماً)، لحماية الحصص المكتملة من الإبطال عند تعديل أو حذف الغياب المرتبط بها.
   - مطابقة الهوية بدقة: المطابقة بالمعرف `TeacherId` والسماح بمطابقة الاسم للسجلات القديمة التي تفتقر للمعرف (`c.TeacherId == null`).
   - استبعاد حصص الأساتذة الآخرين والتواريخ والسنوات الأخرى.
2. **تسوية الحصص التعويضية الذرية وحماية المكتمل منها (`ReconcileSessionsAsync`)**:
   - تنفيذ الحذف المنطقي للمعرفات المطلوبة في `toDeleteIds` بضبط `DeletedAt = now`.
   - **حماية الحصص المكتملة**: في حال محاولة حذف أي حصة مكتملة (`Compensated == true`)، يتم رفض العملية فوراً برمي `BusinessRuleException("لا يمكن تعديل أو حذف الغياب لوجود حصص تعويضية مكتملة مرتبطة به. يرجى التراجع عن إنجاز التعويض أولاً.")`.
   - إضافة الحصص الجديدة في `toAdd` مع إزالة التكرار مع الحصص الحية القائمة وداخل الدفعة نفسها.
   - المشاركة التلقائية في المعاملة المحيطة لوحدة العمل (`_db.HasActiveUnit`) أو بدء معاملة مستقلة وإنهائها بنجاح.

---

## 2. اختبارات التكامل الحقيقية المضافة (`StaffAttendanceAndCompensationIntegrationTests.cs`)

تم إنشاء ملف اختبارات تكامل متكامل لقاعدة البيانات الحقيقية:
`dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/StaffAttendanceAndCompensationIntegrationTests.cs`
باستخدام قاعدة بيانات SQLCipher حقيقية وترحيلات EF Core الرسمية (`MigrateAsync`).

تغطي الاختبارات الحالات التالية:
1. `BatchInsertDetectsFullDayVsHalfDayOverlapAndIntraBatchDuplicates`:
   - السماح بصباح ومساء في نفس اليوم.
   - منع يوم كامل متعارض مع نصف يوم.
   - كشف التكرار داخل الدفعة بالترتيبين العادي والمعكوس.
2. `BatchInsertDistinguishesTeachersWithSameNameByTeacherIdAndMatchesTrimmedNameForLegacy`:
   - تمييز الأساتذة بالمعرف `TeacherId` ومطابقة الاسم للسجلات القديمة.
3. `UpdateAllowsSelfUpdateAndRejectsOverlapConflict`:
   - قبول التعديل الذاتي دون تعارض.
   - رفض التعديل الذي ينشئ تعارضاً مع سجل آخر (Morning -> FullDay أو Afternoon -> Morning).
4. `UpdateRejectsMissingRecordSoftDeletedRecordAndSchoolYearMismatch`:
   - رفض السجل غير الموجود.
   - رفض تعديل السجل المحذوف منطقياً.
   - رفض تعديل سجل لا ينتمي للسنة الدراسية للطلب.
5. `DeleteSoftDeletesAndExcludesFromQueriesAndConflicts`:
   - التأكد من ضبط `DeletedAt` وبقاء السجل في الجدول للتدقيق واستبعاده من الاستعلامات وفحوصات التعارض اللاحقة.
6. `CompensationGetSessionsForTeacherAndDateIncludesCompletedOldRowsWithoutSixtyDayCap`:
   - التأكد من أن `QueryAsync` يطبق حد الـ 60 يوماً بينما `GetSessionsForTeacherAndDateAsync` لا يطبقه ويعيد الحصص المكتملة القديمة لحماية الإنجاز.
7. `CompensationReconcileSessionsDeletesAndInsertsAtomically`:
   - تسوية الحصص بحذف القديم منطقياً وإضافة الجديد بدون تكرار.
8. `CompensationReconcileSessionsRejectsDeletingCompletedHistory`:
   - رفض حذف الحصص المكتملة وحماية تاريخ الإنجاز.
9. `AtomicRollbackWhenReconciliationFailsRollsBackAttendanceUpdate`:
   - اختبار التراجع الذري عبر `IUnitOfWork` و `AmbientDbScope`: عند فشل تسوية التعويضات بسبب حصة مكتملة، يتم التراجع عن تعديل سجل الحضور بالكامل ولا يطرأ عليه أي تغيير في قاعدة البيانات.

---

## 3. نتائج البناء والتحقق (Build & Test Verification)

### أوامر البناء:
```powershell
dotnet build dotnet/src/Pencil2.Infrastructure/Pencil2.Infrastructure.csproj --no-restore -v minimal
```
- **النتيجة**: نجاح البناء (0 تحذيرات، 0 أخطاء).

### أوامر الاختبار:
```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --no-restore --filter "FullyQualifiedName~StaffAttendanceAndCompensationIntegrationTests" -v minimal
```
- **النتيجة**:
  - **Passed**: 9
  - **Failed**: 0
  - **Skipped**: 0
  - **المدة**: 32 ثانية

```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --no-restore --filter "FullyQualifiedName~StaffAttendance|FullyQualifiedName~Compensation|FullyQualifiedName~StaffRepository" -v minimal
```
- **النتيجة**:
  - **Passed**: 11
  - **Failed**: 0
  - **Skipped**: 0
  - **المدة**: 30 ثانية

---

## 4. الملفات المعدلة والمضافة (Changed & Created Files)

- **الملفات المعدلة**:
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfStaffAttendanceRepository.cs`
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfCompensationRepository.cs`
- **الملفات المضافة**:
  - `dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/StaffAttendanceAndCompensationIntegrationTests.cs`
  - `.scratch/staff-attendance-repair/persistence-report.md`

---

## 5. القيود والملاحظات (Limitations & Notes)

- التعديلات التزمت التزاماً صارماً بملكية المسار C ولم تمس أي ملف مملوك للمسارين A أو B.
- تم الالتزام بالعقود والتواقيع المركزية التي أقرها المسار A في `backend-coordination.md` و `StaffPorts.cs`.
- لم يتم إجراء أي تعديل موسع أو غير مبرر على `DbContext` أو ملفات الترحيل، حيث كفت بنية الكيانات الحالية بوجود الفهارس والتدقيق والحذف المنطقي.
