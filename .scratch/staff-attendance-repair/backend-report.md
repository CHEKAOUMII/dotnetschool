# تقرير تنفيذ المسار الخلفي (Lane A: Application/Backend Report)

**تاريخ التقرير**: 2026-11-08  
**المسار**: Lane A (Application & Domain Business Rules)  
**النموذج**: Gemini 3.8 Flash (thinking_level=high)  
**المرجع الأساسي للتكليف**: `.scratch/staff-attendance-repair/spec.md` و `.scratch/staff-attendance-repair/parallel-work.md`

---

## 1. نطاق الملكية والملفات المعدلة (Scope & Ownership)

وفق توجيه المستخدم لتقسيم العمل بالتوازي بين 3 وكلاء، التزم المسار A بالمسؤولية الكاملة عن طبقة التطبيق وقواعد العمل البرمجية دون المساس بواجهات المستخدم (Lane B) أو مستودعات التخزين وقواعد البيانات المباشرة (Lane C):

### ملفات الإنتاج المعدلة:
1. `dotnet/src/Pencil2.Application/Staff/StaffOptions.cs`:
   - تفعيل الخيارات القياسية افتراضيًا: `CompensationOptions(HonorAbsencePeriod = true)` و `DailyReportOptions(DedupeSessions = true)`.
2. `dotnet/src/Pencil2.Application/Staff/StaffServiceContracts.cs`:
   - تثبيت حقل المصادقة الرسمي مع الواجهة: `bool AcknowledgeNoTimetable = false` في `StaffAttendanceSaveRequest`.
3. `dotnet/src/Pencil2.Application/Staff/StaffPorts.cs`:
   - إضافة `FindByIdAsync(int id, CancellationToken ct = default)` إلى `IStaffAttendanceRepository`.
   - إضافة منافذ التسوية إلى `ICompensationRepository`:
     - `GetSessionsForTeacherAndDateAsync(string schoolYear, int? teacherId, string teacherName, DateOnly targetDate, CancellationToken ct = default)` (تم استخدام `targetDate` لتفادي تعارض CA1716 مع الكلمة المحجوزة `Date`).
     - `ReconcileSessionsAsync(IReadOnlyList<int> toDeleteIds, IReadOnlyList<CompensationSession> toAdd, CancellationToken ct = default)`.
4. `dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs`:
   - تطبيق التحقق من حدود السنة الدراسية (1 أغسطس إلى 31 يوليو) عبر `SchoolYearCalendar.ParseYears`.
   - التحقق الصارم من صيغة وقت الوصول `HH:mm` وتوحيد تخزينه، وحدود مدة التأخر (1 إلى 480 دقيقة).
   - التمييز بين غياب جدول المؤسسة (اشتراط `AcknowledgeNoTimetable`) وعدم مطابقة الأستاذ للجدول (رفض الحفظ برسالة تصحيح الربط).
   - تنفيذ التسوية الذرية للتعويضات المشتقة عند التعديل والحذف عبر `IUnitOfWork` و `_compensationRepo`.
   - رفض التعديل أو الحذف بالكامل عند وجود حصة تعويضية مكتملة ملغاة، مع التراجع الذري ودون أي تعديل جزئي.
5. `dotnet/src/Pencil2.Application/Staff/DailyReportService.cs`:
   - تجميع سجلات الأستاذ في اليوم دون إسقاط أي من فترتيه، بحيث يُنتج غياب الصباح والمساء معًا 4 حصص دون تكرار أو إسقاط.
6. `dotnet/src/Pencil2.Application/Staff/CompensationService.cs`:
   - التوافق الكامل مع الإعداد الافتراضي الفعّال `HonorAbsencePeriod = true`.

### ملفات التنسيق والاختبارات:
- `.scratch/staff-attendance-repair/backend-coordination.md`: توثيق العقود والتوقيعات وآلية المعاملات الذرية لزملائنا في المسارين B و C.
- تحديث محاكيات الاختبارات (Fakes) في `dotnet/tests/Pencil2.Application.Tests/Staff/`:
  - `StaffAttendanceServiceTests.cs`
  - `StaffAttendanceServiceClosedYearTests.cs`
  - `CompensationServiceTests.cs`
  - `CompensationServiceClosedYearTests.cs`
  - `DailyReportServiceTests.cs`
  - `TeacherPerformanceServiceTests.cs`
  - `AffectedSectionsResolverTests.cs`

---

## 2. ما تم إنجازه وفق مراحل الخطة (Phases Completed)

### المرحلة 2: توحيد حساب أثر الغياب
- أصبحت الخيارات الافتراضية تحترم فترة الغياب (`HonorAbsencePeriod = true`) وتمنع تكرار الحصص (`DedupeSessions = true`).
- في التقرير اليومي، عند تسجيل نصفي يوم للأستاذ نفسه في نفس اليوم (صباح + مساء)، تجمع السجلات لتمثيل يوم كامل ينتج عنه 4 حصص تعويضية (حصتان صباحيتان وحصتان مسائيتان) دون إسقاط إحدى الفترتين.
- تم الإبقاء على إمكانية التمرير الصريح لوضع التوافق القديم لاختبارات الانحدار.

### المرحلة 3 و 5: التحقق من البيانات وضوابط جدول الحصص
- **حدود التواريخ**: التحقق من أن تاريخ البداية والنهاية يقعان حصرًا ضمن السنة الدراسية للبيانات (من 01/08 إلى 31/07). يتم رفض التواريخ السابقة أو اللاحقة (مثل رفض 2026-07-31 لسنة 2026/2027 وقبول 2026-08-01) مع رسالة `BusinessRuleException` واضحة بالعربية.
- **وقت التأخر**: التحقق الدقيق من تنسيق `HH:mm` عبر `TimeOnly.TryParseExact` وتخزين الوقت بالصيغة الموحدة؛ والتحقق من أن مدة التأخر بين 1 و 480 دقيقة.
- **إقرار عدم وجود جدول مقابل عدم مطابقة الأستاذ**:
  - إذا كان جدول المؤسسة غير موجود: يُرفض الحفظ التلقائي الصامت؛ ويُشترط التمرير الصريح لـ `AcknowledgeNoTimetable = true` للسماح بالحفظ اليدوي.
  - إذا كان جدول المؤسسة موجودًا ولكن الأستاذ غير مسجل له أي حصص في الجدول: يُرفض الحفظ تمامًا برسالة تطالب بتصحيح الربط في جدول الحصص.
- **فحص وجود السجل وسنة البيانات**: عند التعديل والحذف، يتم التحقق من وجود السجل في قاعدة البيانات ومطابقة سنته الدراسية للسنة النشطة قبل إجراء أي تعديل.

### المرحلة 4: التسوية الذرية للتعويضات عند التعديل والحذف
- تنفيذ دالة التسوية `ReconcileTeacherDateCompensationAsync` واستدعاؤها داخل غلاف معاملة `_unitOfWork.ExecuteAsync(...)`.
- عند تعديل فترة الغياب أو تاريخه أو حذفه:
  - استرجاع الحصص التعويضية القائمة للأستاذ في ذلك التاريخ.
  - اشتقاق الحصص المتوقعة من سجلات الغياب المتبقية الفعالة.
  - الحصص التي أصبحت ملغاة:
    - إذا كانت أي منها **مكتملة** (`Compensated == true`): يتم إلقاء `BusinessRuleException` وإلغاء العملية بالكامل والتراجع عن تعديل الغياب، لحماية تاريخ الإنجاز.
    - إذا كانت **معلقة**: يتم حذفها منطقيًا عبر تمرير معرّفاتها إلى `ReconcileSessionsAsync`.
  - الحصص الجديدة المفقودة يتم إنشاؤها وإضافتها دون تكرار.

---

## 3. نتائج الاختبارات المركزة (Verification Results)

تم تشغيل الاختبارات المركزة لطبقة التطبيق عبر الأمر المعتمد:
```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~Staff" -v minimal
```

**النتيجة**:
```text
Passed!  - Failed: 0, Passed: 201, Skipped: 0, Total: 201, Duration: 179 ms - Pencil2.Application.Tests.dll (net10.0)
```
- نجاح 201 من أصل 201 اختبار في حزمة `Pencil2.Application.Tests/Staff`.
- شملت الاختبارات الجديدة والمعدلة:
  1. رفض التواريخ خارج السنة الدراسية وقبول تواريخ الحدود (01/08 و 31/07).
  2. رفض صيغ وقت الوصول غير المطابقة لتنسيق `HH:mm`.
  3. رفض الحفظ اليدوي بدون جدول عند غياب الإقرار (`AcknowledgeNoTimetable = false`).
  4. رفض الحفظ عند عدم مطابقة الأستاذ لجدول الحصص القائم.
  5. تسوية الحصص المعلقة عند تعديل الغياب من الصباح إلى المساء.
  6. الحذف المنطقي للحصص المعلقة عند حذف الغياب.
  7. منع تعديل أو حذف الغياب عند ارتباطه بحصة تعويضية مكتملة مع إلغاء المعاملة بالكامل.
  8. إنتاج 4 حصص تعويضية عند تسجيل غياب صباح ومساء للأستاذ نفسه في نفس اليوم.

**ملاحظة خط الأساس (Baseline Drift)**:
- اختبار `GoldenManifestTests.ManifestPinsEveryFixtureBySha256` يحتوي على عدم تطابق مسبق في تجزئة SHA256 لملف `student-averages.json` وهو خلل خط أساس معروف وموثق ومستثنى من نطاق التكليف.

---

## 4. الجاهزية والتكامل مع المسارين B و C

1. **مع المسار B (الواجهة)**:
   - العقد `StaffAttendanceSaveRequest` يتضمن الحقل المتفق عليه `AcknowledgeNoTimetable` (افتراضيًا `false`) وهو جاهز للاستخدام في نافذة التأكيد في `StaffAttendanceViewModel`.
2. **مع المسار C (التخزين والبنية التحتية)**:
   - تم تثبيت توقيعات المنافذ في `StaffPorts.cs` مع `targetDate` لتفادي CA1716.
   - البنية التحتية تمتلك الآن عقود `FindByIdAsync` و `GetSessionsForTeacherAndDateAsync` و `ReconcileSessionsAsync` لتنفيذها واختبارها في `EfStaffAttendanceRepository` و `EfCompensationRepository`.
