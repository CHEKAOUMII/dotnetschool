# وثيقة التنسيق البرمجي لخلفية النظام (Lane A: Application/Backend Coordination)

**تاريخ التحديث**: 2026-11-08  
**المسؤول**: Lane A (Application/Backend)  
**المعنيون**: Lane B (UI / ViewModel / XAML / Resources / App.Tests), Lane C (Infrastructure / Repositories / Migrations / Infra Tests)

---

## 1. العقود المركزية المعتمدة (Central Contracts in `Pencil2.Application`)

### أ. عقد طلب الحفظ والتعديل (`StaffAttendanceSaveRequest` في `StaffServiceContracts.cs`)
تم اعتماد الحقل التالي كعقد رسمي ومصادفة بين الواجهة (Lane B) والخدمة (Lane A):
```csharp
public sealed record StaffAttendanceSaveRequest(
    int? Id,
    int? TeacherId,
    string TeacherName,
    string? Subject,
    AttendanceType Type,
    AbsencePeriod Period,
    DateOnly From,
    DateOnly? To,
    string? Reason,
    string? ArrivalTime,
    int? LateDurationMinutes,
    string? Notes,
    bool AcknowledgeNoTimetable = false);
```
- **السلوك المتفق عليه**:
  - إذا لم تكن هناك بيانات لجدول حصص المؤسسة (`!hasTimetable`)، يُرفض الحفظ ما لم يمرر `AcknowledgeNoTimetable = true`.
  - إذا كانت بيانات الجدول موجودة ولكن الأستاذ غير مطابق (`lessons.Count == 0`)، يُرفض الحفظ برسالة تصحيح الربط ولا يُسمح بالتسجيل اليدوي.

---

### ب. منافذ المستودعات المطلوبة من Lane C (`StaffPorts.cs`)

#### 1) منفذ `IStaffAttendanceRepository`:
```csharp
Task<StaffAttendanceRecord?> FindByIdAsync(int id, CancellationToken ct = default);
```
- البحث عن سجل غياب/تأخر حي بالمعرف، واستبعاد المحذوف منطقياً (`DeletedAt == null`).

#### 2) منفذ `ICompensationRepository`:
```csharp
Task<IReadOnlyList<CompensationSession>> GetSessionsForTeacherAndDateAsync(
    string schoolYear, int? teacherId, string teacherName, DateOnly targetDate, CancellationToken ct = default);

Task ReconcileSessionsAsync(
    IReadOnlyList<int> toDeleteIds, IReadOnlyList<CompensationSession> toAdd, CancellationToken ct = default);
```
- `GetSessionsForTeacherAndDateAsync`: إرجاع جميع الحصص التعويضية الحية (`DeletedAt == null`) للأستاذ في التاريخ المحدد والسنة المحددة، دون تقييد بحد الـ 60 يوماً. يتم التطابق بالمعرف `TeacherId` إذا توفر، وإلا بالاسم المجرّد.
- `ReconcileSessionsAsync`: حذف منطقي للمعرفات `toDeleteIds` بضبط `DeletedAt = now`، وإضافة الحصص الجديدة في `toAdd`، ضمن السياق المعاملي المحيط.

---

## 2. تصميم المعاملات والتسوية الذرية (Reconciliation & Transaction Design)

1. **الذرية عبر `IUnitOfWork` / `AmbientDbScope`**:
   - خدمة `StaffAttendanceService` تلتف حول كل عملية تعديل `UpdateAsync` أو حذف `DeleteAsync` بواسطة `_unitOfWork.ExecuteAsync(...)`.
   - يتم التحقق من وجود السجل ومطابقة سنته الدراسية داخل المعاملة.
2. **قواعد تسوية التعويضات المشتقة**:
   - عند تعديل أو حذف سجل غياب، تستعلم الخدمة عن الحصص التعويضية الحالية عبر `GetSessionsForTeacherAndDateAsync`.
   - إذا لم يسبق توليد حصص تعويضية لهذا الأستاذ والتاريخ، لا يُفرض توليد مبكر تلقائي.
   - إذا كانت هناك حصص تعويضية قائمة:
     - تُشتق الحصص المتوقعة من سجلات الغياب المتبقية لذلك اليوم (بعد التعديل أو الحذف).
     - الحصص الزائدة التي لم تعد مطلوبة:
       - إذا كانت أي منها **مكتملة** (`Compensated == true`)، **تُرفض العملية بالكامل فوراً** وتُلقى `BusinessRuleException` برسالة عربية: `"لا يمكن تعديل أو حذف الغياب لوجود حصص تعويضية مكتملة مرتبطة به. يرجى التراجع عن إنجاز التعويض أولاً."` فتتراجع المعاملة كلياً ولا يتغير سجل الحضور.
       - إذا كانت معلقة، تُمرر معرفاتها كـ `toDeleteIds` للحذف المنطقي.
     - الحصص الناقصة الجديدة تُضاف كـ `toAdd`.

---

## 3. قواعد منع التعارض (Lane C: `FindConflict`)
- استبعاد السجلات المحذوفة منطقياً (`DeletedAt.HasValue`).
- استبعاد السجل نفسه عند التعديل (`candidate.Id == record.Id`).
- تطابق المعرف `TeacherId` إن وُجد، وإلا تطابق الاسم المجرّد.
- تطابق التاريخ `AttendanceDate`.
- `Late` يتعارض مع `Late`.
- `Absence`:
  - `FullDay` يتعارض مع `FullDay` ومع `Morning` ومع `Afternoon`.
  - `Morning` يتعارض مع `Morning`.
  - `Afternoon` يتعارض مع `Afternoon`.
  - `Morning` و `Afternoon` منفصلان ولا يتعارضان (يُسمح بتسجيل نصف يوم صباح ونصف يوم مساء لنفس الأستاذ في نفس اليوم).
