# تقرير مراجعة الكود وتنظيفه وتحسينه (`dotnet/src`)

- **التاريخ:** 2026-12-13
- **النطاق:** مشاريع الحلّ في `dotnet/src/` (`Pencil2.App`، `Pencil2.UI`، `Pencil2.Domain`، `Pencil2.Application`، `Pencil2.Contracts`، `Pencil2.Infrastructure`، `Pencil2.Infrastructure.PostgreSql`، `Pencil2.Server`، `Pencil2.Migrator`) مع التحقق من المراجع عبر كامل `dotnet/` (بما في ذلك `.xaml` و`dotnet/tests/`).
- **الوضع:** مسح قرائي فقط (لم يتم تعديل أي ملف مصدري بعد).
- **ملاحظة حول حالة نسخة العمل:** توجد حالياً في `git status` تغييرات غير مثبّتة (`295` ملفاً) تشمل عملاً نشطاً في `Pencil2.Server/Monitoring/` وتحديثات متزامنة وتنظيفات سابقة (مثل `StaffReportPrintHelper.cs` وتقليص `DailyReportPrintService.cs` و`TimetableGridModel.cs`). تم استبعاد ملفات `Monitoring/` النشطة من مقترحات التعديل.

---

## أولاً: الكود الميت وغير المستعمل

- **[F1] (المخاطرة: منخفضة)** `dotnet/src/Pencil2.Contracts/Client/CorrespondenceReadClient.cs:12-43`
  - **الوضع الحالي:** الواجهة `ICorrespondenceReadClient` غير مستعملة في أي ملف خارج ملف تعريفها (إذ يعتمد `PilotCorrespondenceReader` على الصنف `CorrespondenceReadHttpClient` مباشرة).
  - **التحسين:** حذف الواجهة `ICorrespondenceReadClient` وإزالة تنفيذها من `CorrespondenceReadHttpClient` (توفير ~32 سطراً).

- **[F2] (المخاطرة: منخفضة / قرار مالك)** `dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs:12-21` و`dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:14-150`
  - **الوضع الحالي:** الدالة `AddStaffSharedBlocks` غير مستدعاة نهائياً في التطبيق، وخدمة `PrintPreviewService` لا توجد لها أي إشارات تشغيلية خارج ملفها واختبارها `dotnet/tests/Pencil2.App.Tests/Common/PrintPreviewServiceTests.cs` (بينما يعتمد التطبيق على `IDocumentOutputService` و`FlowDocumentPrintHelper`).
  - **التحسين:** حذف `SharedBlocksComposition.cs` و`PrintPreviewService.cs` (وملف الاختبار المرتبط بعد الموافقة) ما لم تكن مخصصة لربط مستقبلي، توفير ~170 سطراً مصدرياً.

- **[F3] (المخاطرة: منخفضة)** `dotnet/src/Pencil2.Application/Timetable/TimetableSlots.cs:14-17`
  - **الوضع الحالي:** السجل `TimetableSlot` غير مستعمل في أي ملف آخر داخل الحلّ أو الاختبارات.
  - **التحسين:** حذفه (توفير ~5 أسطر).

- **[F4] (المخاطرة: منخفضة)** `dotnet/src/Pencil2.Domain/Profile/OrientationErrors.cs:7-35,100-115`
  - **الوضع الحالي:** الدوال `GetDefinition` و`IsShared` و`IsPageOnly` والقائمة `LockedSharedCodes` والثابت `HardMaxSkipReasons` والنوعان `OrientationSeverity` و`OrientationErrorDefinition` لا يوجد لها أي مستدعٍ خارج الملف نفسه.
  - **التحسين:** حذف الدوال والأعضاء غير المستعملة والإبقاء فقط على الثوابت والمجموعات المستعملة (`MaxSkipReasons`، `UnknownMessage`، `InternalErrorCode`، `TransitionTypes`، وتوفير ما يصل إلى ~85 سطراً إذا لم تعد هناك حاجة لقاموسي `Shared`/`PageOnly` كمرجع).

- **[F5] (المخاطرة: منخفضة)** دوال وسجلات عامة في `Pencil2.Infrastructure` بلا أي مستدعٍ في كامل `dotnet/`:
  - `WriteDpapiOnlyKeyFile` في `dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs:335-356`
  - `BackfillAudits` في `dotnet/src/Pencil2.Infrastructure/Importer/TimestampNormalizer.cs:158-163`
  - `IsLookupBoundColumn` في `dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/LookupImportProvenance.cs:34-36`
  - `CountByStatusAsync` في `dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/UnresolvedWorklistService.cs:67-68`
  - `AliasGlobalsMigrationResult` و`MigrateGlobalsAsync` في `dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/AliasMigration.cs:304-307,384-396`
  - **التحسين:** حذف هذه الأعضاء الميتة (توفير ~45 سطراً).

- **[F6] (المخاطرة: منخفضة)** `dotnet/src/Pencil2.Migrator/AccountPreflight.cs:76-93`
  - **الوضع الحالي:** الحقول الخاصة `KnownCurrentRoleSet` و`DirecteurInputs` و`RetiredPlaceholderRoles` والدالة `IsKnownCurrentRole` غير مستخدمة في الملف أو خارجه.
  - **التحسين:** حذفها (توفير ~18 سطراً).

- **[F7] (المخاطرة: منخفضة)** معاملات `IDbContextFactory<Pencil2DbContext> dbFactory` / `factory` غير مستخدمة داخل عشرات دوال الـ Endpoints في `dotnet/src/Pencil2.Server/Endpoints/`:
  - أمثلة محققة: `ClassCouncilOverviewEndpoints.cs:65,146`، `CorrespondenceEndpoints.cs:198`، `InspectorEndpoints.cs:32,40,47,54,70` (وعدد من ملفات Endpoints الأخرى مثل `DailyAbsencesEndpoints.cs` و`GradeWorkflowEndpoints.cs` و`RosterEndpoints.cs` و`StaffOperationsEndpoints.cs`).
  - **التحسين:** إزالة المعاملات غير المستخدمة من تواقيع الدوال لتقليص التوقيعات وتنظيف الحقن.

- **[F8] (المخاطرة: متوسطة / قرار مالك)** `dotnet/src/Pencil2.App/StudentProfile/Prototype/SharedStudentWindow.xaml.cs:1-99` و`dotnet/src/Pencil2.App/App.xaml.cs:43-52`
  - **الوضع الحالي:** نافذة تجريبية قديمة تُفتح فقط في وضع `DEBUG` عبر `--shared-student-prototype`، ولها استثناءات صريحة في `MvvmArchitectureTests.cs:115-116` و`XamlDesignRulesAllowlist.cs`.
  - **التحسين:** حذف مجلد `Prototype` والشرط في `App.xaml.cs` وتنظيف قوائم السماح في الاختبارات إذا انتهى الغرض التجريبي منها.

---

## ثانياً: تقليص الأسطر وإزالة التكرار (Optimisation & Deduplication)

- **[F9] (المخاطرة: منخفضة)** `dotnet/src/Pencil2.Contracts/Client/`
  - **الوضع الحالي:** تكرار شبه حرفي لدوال النقل (`ObserveConfigVersion`، `CreateApiExceptionAsync`، `AttachOptionalHeader`، `JsonOptions`) في أكثر من 12 عميل HTTP (`ClassCouncilOverviewClient.cs`، `CorrespondenceReadClient.cs`، `GradeSheetOverviewClient.cs`، `GradeStoreHttpClient.cs`، `ImportCenterPilotClient.cs`، `OrientationClient.cs`، `PilotMassarRosterPreviewClient.cs`، `StaffOperationsClient.cs`، `StudentManagementClient.cs`، `StudentProfileFullHttpClient.cs`، `TimetableReadSliceHttpClient.cs`، `TimetableRedistributionClient.cs` — نحو 90 سطراً مكرراً في كل ملف).
  - **التحسين:** استخراج صنف أساسي أو مساعد داخلي مشترك في `Pencil2.Contracts.Client` يتولى الإرسال ورصد `X-Config-Version` وتحليل `ApiErrorResponse`، مما يقلص الحجم بنحو **800–1,000 سطر** مع الحفاظ التام على الواجهات العامة والسلوك.

- **[F10] (المخاطرة: منخفضة)** `dotnet/src/Pencil2.Server/Endpoints/`
  - **الوضع الحالي:** تكرار الدالتين الخاصتين `RequireActiveContext` و`BadRequest` حرفياً في عدة ملفات (`AcademicFacadesEndpoints.cs:406-444`، `ClassCouncilOverviewEndpoints.cs:396-460`، `CorrespondenceEndpoints.cs:213-230`، وملفات `CalendarAndSettingsEndpoints.cs` و`DailyAbsencesEndpoints.cs` و`GradeStoreEndpoints.cs` و`ImportCenterEndpoints.cs` و`ImportStagingEndpoints.cs`).
  - **التحسين:** توحيدهما في فئة مساعدة داخلية واحدة تحت `Pencil2.Server/Endpoints/` (توفير ~120–160 سطراً).

- **[F11] (المخاطرة: منخفضة)** خدمات الطباعة بـ `FlowDocument` في `Pencil2.App` خارج مجلد `Staff/`:
  - `dotnet/src/Pencil2.App/Grades/Documents/ExamPaperTrackingPrintService.cs:16-192`
  - `dotnet/src/Pencil2.App/Grades/Documents/PeriodicGradeSheetPrintService.cs:23-258`
  - `dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:34-213`
  - `dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:40-228`
  - `dotnet/src/Pencil2.App/Orientation/Documents/OrientationPrintService.cs:17-258`
  - `dotnet/src/Pencil2.App/Councils/Documents/ClassCouncilPrintService.cs:42-347`
  - **الوضع الحالي:** تكرار تهيئة `FlowDocument` و`HeaderCell` و`BodyCell` و`StyleCell` وتذييل الاعتماد/التاريخ في كل خدمة طباعة، رغم وجود `StaffReportPrintHelper.cs` في `Staff/`.
  - **التحسين:** توسيع `dotnet/src/Pencil2.App/Common/Documents/FlowDocumentPrintHelper.cs` بدوال مشتركة لبناء الوثيقة والجداول والخلايا والتذييل، توفير ~250–350 سطراً.

---

## ثالثاً: استبدال الأساليب القديمة بخصائص .NET 10 / C# 14 الحديثة

- **[F12] (المخاطرة: منخفضة)** التعابير النمطية المترجمة وقت التشغيل (`RegexOptions.Compiled`)
  - **الوضع الحالي:** يوجد `67` موضعاً لـ `static readonly Regex ... = new(..., RegexOptions.Compiled)` في `Pencil2.Application` و`Pencil2.Infrastructure` مقابل `19` فقط تستخدم `[GeneratedRegex]`؛ ومن الأمثلة المباشرة `dotnet/src/Pencil2.Application/Staff/TeacherNameSanitizer.cs:116-133` (يعرّف `partial class RegexCache` أصلاً) و`dotnet/src/Pencil2.Application/Profile/OrientationService.cs:918`.
  - **التحسين:** تحويل التعابير النمطية الثابتة إلى `[GeneratedRegex]` لتوليد الشيفرة وقت البناء وتقليل زمن البدء وتخصيصات الذاكرة.

- **[F13] (المخاطرة: منخفضة)** المنشآت والمجموعات والخصائص القديمة في ViewModels والخدمات (مع الالتزام التام بقواعد `MvvmArchitectureTests.cs` التي تشترط `GuardedCommand` وتمنع `[RelayCommand]`):
  - **الوضع الحالي:**
    - استخدام منشآت طويلة وحقول `private readonly` و`new ObservableCollection<T>()` / `new List<T>()` وخصائص يدوية في ملفات مثل `dotnet/src/Pencil2.App/Exams/ExamsRoomsViewModel.cs:13-55` و`ExamsScheduleViewModel.cs:13-58` و`ProctorsViewModel.cs:13-43`.
    - نحو `878` موضعاً عبر `dotnet/src/` ما زالت تستخدم `Array.Empty<T>()` / `Enumerable.Empty<T>()` / `new List<T>()` / `new Dictionary<K, V>()` بدلاً من تعابير المجموعات `[]`.
  - **التحسين:** التحديث التدريجي إلى Primary Constructors و`[]` و`[ObservableProperty]` حيثما يقلص الأسطر ويزيد الوضوح دون المساس بربط XAML أو سلوك التحقق.

---

## خطة الدفعات المقترحة للتنفيذ (بعد الاعتماد)

1. **الدفعة 1 (تنظيف الكود الميت، مخاطرة منخفضة):** `F1, F3, F4, F5, F6, F7`
2. **الدفعة 2 (تحديث C# و`[GeneratedRegex]` وتقليص ViewModels، مخاطرة منخفضة):** `F12, F13`
3. **الدفعة 3 (توحيد النقل في `Pencil2.Contracts` ومساعدات `Pencil2.Server/Endpoints`، مخاطرة منخفضة):** `F9, F10`
4. **الدفعة 4 (توحيد خدمات الطباعة في `Pencil2.App`، مخاطرة منخفضة):** `F11`
5. **مؤجل لقرارك (`F2`, `F8`):** إزالة `PrintPreviewService` + `SharedBlocksComposition` ونافذة التجربة `SharedStudentWindow` لارتباطهما بملفات اختبار/سماح معماري.

> [!IMPORTANT]
> بعد كل دفعة معتمدة يتم تشغيل `dotnet build` ثم `dotnet test`، والتراجع الفوري عن أي دفعة تفشل في البناء أو الاختبارات، مع الانتباه إلى أن أي تعديل في `Pencil2.Server` أو المشاريع المشتركة يتطلب إعادة بناء ونشر `Pencil2.Server` على `https://nibras.flashhub.net/`.
