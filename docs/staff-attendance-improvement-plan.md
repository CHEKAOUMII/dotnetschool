# خطة تنفيذ مفصّلة — تحسين جودة الكود وتصميم صفحة «الحضور والغياب» (`StaffAttendance`)

- **التاريخ:** 2026-11-18
- **النطاق:** صفحة حضور وغياب الموظفين (`staff-attendance`) عبر الطبقات الأربع (`Pencil2.UI`، `Pencil2.Application`، `Pencil2.Infrastructure`، `Pencil2.App`) ومجموعات الاختبار المرتبطة بها.
- **المرجعيات المعتمدة:**
  - [`GLOSSARY.md`](../GLOSSARY.md) — ضبط مصطلحات السنة الدراسية (`سنة الجلسة`، `السنة الدراسية الحالية`، `سنة البيانات`).
  - [`.impeccable.md`](../.impeccable.md) — الهوية الإدارية الهادئة، دعم الوضعين الفاتح والداكن، وضوح وضع التعديل ونطاق الحفظ.
  - [`dotnet/docs/ui/ux-rules.md`](../dotnet/docs/ui/ux-rules.md) — صيغة التاريخ الموحّدة `dd/MM/yyyy`، قاموس الأفعال، قواعد الجداول والنماذج وحالات الفراغ والاختصارات.
  - [`UI-UX.md`](../UI-UX.md) و[`skills/pencil2-ui/SKILL.md`](../skills/pencil2-ui/SKILL.md) — عقود `Pencil2.UI`، عدم استخدام ألوان ثابتة، `LookupPicker`، `FocusRecovery`، و`LiveAnnouncer`.

---

## 1. الملخص التنفيذي والأهداف

تهدف هذه الخطة إلى معالجة أربع مجموعات من المشاكل المرصودة في الصفحة الحالية:

1. **إصلاح الأعطال الحرجة الظاهرة والسلوكية:** اقتطاع عمود «التوقيت»، تضارب صيغة التاريخ مع خطر قلب اليوم والشهر بصمت (`TryParse` بـ `InvariantCulture`)، تفريغ الجدول عند كتابة أول حرف في تصفية التاريخ، اختفاء الجدول أثناء مربع تأكيد الحذف، عدم تزامن قائمة الأساتذة بعد التعديل/الإلغاء، خطأ ترقيم الصفوف بعد الحذف، خطأ إطار شارة «تأخر»، وغياب تنبيه السنة المغلقة (`IAcademicWriteGuard`).
2. **تحسين التخطيط وتجربة المستخدم (UI / UX):** إزالة التمرير المزدوج والفراغ السفلي الكبير (`MaxHeight="420"` داخل `ScrollViewer`)، جعل نموذج التسجيل سياقياً مدمجاً وقابلاً للطي، توسيع التصفية لتشمل الأستاذ ونطاق التاريخ، تفعيل التحقق على مستوى كل حقل (`FormField.Error`)، تمييز وضع التعديل بصرياً، والفصل بين حالتي «لا توجد سجلات بعد» و«لا توجد نتائج مطابقة للتصفية».
3. **إزالة اختناقات الأداء:** القضاء على استعلامات **N+1** التي تعيد قراءة وفك تشفير JSON جدول الحصص كاملاً حتى 20 مرة لكل صفحة، نقل الترقيم (`Skip`/`Take`) إلى SQLite، ودمج استعلامات الإحصائيات الثلاثة في استعلام واحد مفهرس.
4. **رفع جودة الكود وقابليته للصيانة:** تفكيك `StaffAttendanceViewModel.cs` (1,628 سطراً)، إزالة التكرار والكود الميت (`_compensation`) وفك الاقتران المباشر بالخدمة الملموسة `StaffAttendanceService`.

---

## 2. خريطة الملفات المتأثرة

| الطبقة | الملف | نوع التعديل |
| :--- | :--- | :--- |
| **UI (`Pencil2.UI`)** | `dotnet/src/Pencil2.UI/Icons.cs` | إضافة أيقونة الساعة `Clock` (`\uE823`) لبطاقة التأخر |
| **UI (`Pencil2.UI`)** | `dotnet/src/Pencil2.UI/Controls/DateRangePicker.cs` | توحيد العرض على `dd/MM/yyyy` + `TryParseExact` الآمن |
| **UI (`Pencil2.UI`)** | `dotnet/src/Pencil2.UI/Themes/Templates.Layout.xaml` | تحديث تلميحات `DateRangePicker` إلى `dd/MM/yyyy` |
| **Application** | `dotnet/src/Pencil2.Application/Staff/StaffPorts.cs` | توسيع `StaffAttendanceEntryFilter` (فلتر الأستاذ) + إضافة `QueryPageAsync` على `IStaffAttendanceRepository` |
| **Application** | `dotnet/src/Pencil2.Application/Staff/StaffTimetable.cs` | إضافة قراءة مجمّعة/نطاقية للجدول (`GetTeacherLessonsBatchAsync` أو `IStaffTimetableSnapshot`) على `IStaffTimetableReader` |
| **Application** | `dotnet/src/Pencil2.Application/Staff/StaffAttendanceReasons.cs` *(جديد)* | نقل ثوابت أسباب الغياب (`Options`, `MedicalValue`, `MedicalCertificateLabel`) خارج الكلاس الملموس |
| **Application** | `dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs` | استخدام القراءة المجمّعة للجدول والترقيم الحقيقي من المستودع وثوابت `StaffAttendanceReasons` |
| **Infrastructure** | `dotnet/src/Pencil2.Infrastructure/Repositories/EfStaffAttendanceRepository.cs` | تنفيذ `QueryPageAsync` في SQLite + فلتر الأستاذ + دمج استعلامات `GetStatsAsync` بنطاق تاريخي |
| **Infrastructure** | `dotnet/src/Pencil2.Infrastructure/Repositories/JsonStaffTimetableReader.cs` | تنفيذ قراءة جدول الحصص مرة واحدة لكل دفعة صفوف دون تكرار فك JSON |
| **App (VM)** | `dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs` + ملفات `partial` جديدة | إصلاح الأعطال + تفكيك الـ VM (`Form` / `Impact` / `Registry`) + `IAcademicWriteGuard` + التحقق الحَقلي |
| **App (View)** | `dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml` (+ `.xaml.cs` عند الحاجة) | إصلاح الأعطال البصرية + إعادة هيكلة التخطيط والنموذج السياقي والفلاتر والاختصارات |
| **App (Resources)** | `dotnet/src/Pencil2.App/Resources/Strings.resx` | إضافة المفاتيح الناقصة وتوحيد المصطلحات (`الأقسام المتضررة`، `حفظ التعديلات`، رسائل الفراغ والقراءة فقط) |
| **Tests** | `dotnet/tests/Pencil2.App.Tests/Staff/StaffAttendanceViewModelTests.cs` + `ViewSmokeTests.cs` + `DateRangePickerTests.cs` *(جديد)* | اختبارات الوحدات، تحليل التواريخ، وضع القراءة فقط، واختبار عرض الوضعين الفاتح والداكن |
| **Tests** | `dotnet/tests/Pencil2.Application.Tests/Staff/StaffAttendanceServiceTests.cs` | اختبار عدم تكرار قراءة جدول الحصص (1 مرة بدل N) والترقيم والفلترة بالأستاذ |
| **Tests** | `dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/StaffAttendanceMutationIntegrationTests.cs` | اختبار `QueryPageAsync` و`GetStatsAsync` وفلتر الأستاذ على SQLite |

---

## 3. قرارات التصميم المعتمدة قبل التنفيذ

لتجنّب أي غموض أثناء التنفيذ، تُثبَّت القرارات التالية:

1. **موضع النموذج وتخطيط الصفحة (Collapsible Inline Form):**
   - يبقى نموذج «تسجيل غياب أو تأخر» داخل الصفحة (وليس نافذة منبثقة) لدعم التسجيل اليومي السريع ومعاينة أثر الغياب مباشرة، **ولكن**:
     - يكون **مضغوطاً في سطرين** (بعد إخفاء الحقول غير ذات الصلة بالنوع المختار) و**قابلاً للطي/الإظهار** عبر زر Primary في رأس `PageScaffold` (`+ تسجيل غياب أو تأخر` / `إخفاء النموذج`).
     - يكون **مطوياً افتراضياً في حالة القراءة فقط** (`!CanWrite` أو سنة مغلقة)، ومفتوحاً تلقائياً عند الضغط على «تعديل» في أي صف.
     - يُزال الـ `<ScrollViewer>` الخارجي و`MaxHeight="420"` عن بطاقة الجدول؛ بحيث تأخذ بطاقة الجدول `RowDefinition Height="*"` وتملأ كامل المساحة المتبقية بتمرير وحيد داخل `DataGrid` (مع `MaxHeight="220"` فقط لجدول معاينة الأثر الداخلي عند ظهوره).
2. **عقد التواريخ (`dd/MM/yyyy` في الواجهة و`DateOnly` في المنطق):**
   - كل نص تاريخ معروض للمستخدم (الجدول، معاينة الأثر، `DateRangePicker`، تلميحات الإدخال، رسائل التأكيد) يستخدم `dd/MM/yyyy` حصراً.
   - التحليل النصي للمدخلات يقبل فقط `TryParseExact` بصيغ صريحة (`["dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd"]`) دون `DateOnly.TryParse` الحر، لضمان التوافق مع أي اختبارات قائمة بصيغة `yyyy-MM-dd` ومنع قلب اليوم والشهر نهائياً.
3. **اختيار الأستاذ (`LookupPicker`):**
   - استبدال `ComboBox` الأستاذ في النموذج بـ `ui:LookupPicker` الموجود مسبقاً في `Pencil2.UI` (مع `ArabicTextMatcher` للبحث بالهمزات وتجاهل التشكيل). تبقى تصفية «المادة» اختيارية لتضييق القائمة.
4. **فصل حالات التحميل عن الحفظ والتأكيد:**
   - يقتصر `StateView.IsBusy` على `IsLoadingList` فقط (تحميل/تصفية/ترقيم الجدول)، بينما يستخدم زر «حفظ» حالة `IsSaving` مستقلة، ولا يبدأ أي `Busy` إلا **بعد** موافقة المستخدم على مربع تأكيد الحذف (`_messages.ConfirmAsync`).
5. **توحيد المصطلحات:**
   - اعتماد **«الأقسام المتضررة»** في كل من الجدول ومعاينة الأثر (بدلاً من التذبذب بين «المتضررة» و«المتأثرة»).
   - اعتماد **«حفظ التعديلات»** لزر الحفظ في وضع التعديل وفق قاموس `ux-rules.md`.
   - الحفاظ على شارة `PageScaffold.Badge` بصيغة `سنة البيانات: {0}` وفق `GLOSSARY.md`.

---

## 4. مراحل التنفيذ التفصيلية

### المرحلة 1 (P0): إصلاح الأعطال الحرجة والعيوب البصرية الفورية
**الهدف:** إزالة كل عطب ظاهر في لقطة الشاشة أو خلل وظيفي/بياني قبل إعادة هيكلة التخطيط أو الكود.

#### المهمة 1.1 — توحيد صيغة التاريخ ومنع قلب اليوم والشهر
- **في [`DateRangePicker.cs`](../dotnet/src/Pencil2.UI/Controls/DateRangePicker.cs#L415-L423):**
  - استبدال `FormatDate(DateOnly)` ليُرجع `date.ToString("dd/MM/yyyy", Invariant)`.
  - استبدال `TryParseDate` ليعتمد `DateOnly.TryParseExact(text, ["dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd"], Invariant, DateTimeStyles.None, out date)` وإزالة `DateOnly.TryParse` نهائياً.
  - إضافة خاصية اختيارية أو ثوابت واضحة للـ `Placeholder`/`ToolTip` (`dd/MM/yyyy`) في [`Templates.Layout.xaml`](../dotnet/src/Pencil2.UI/Themes/Templates.Layout.xaml#L913) و[`L930`](../dotnet/src/Pencil2.UI/Themes/Templates.Layout.xaml#L930).
- **في [`StaffAttendanceViewModel.cs`](../dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs):**
  - توحيد `TodayText()` ([L1626](../dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs#L1626))، `EditRow()` ([L1326](../dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs#L1326))، `ToGridRow()` ([L1601](../dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs#L1601))، و`ApplyImpact()` ([L1172](../dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs#L1172)) على `"dd/MM/yyyy"`.
  - تحديث `TryParseDate` ([L1615-L1621](../dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs#L1615-L1621)) بنفس قاعدة `TryParseExact` الصارمة.
- **ملاحظة توافق:** `DateRangePicker` يُستخدم حالياً في `StaffAttendanceView.xaml` فقط (تم التحقق عبر كامل المستودع)، لذا لا يوجد أثر جانبي على صفحات أخرى.

#### المهمة 1.2 — إصلاح تصفية التاريخ ومنع تفريغ الجدول أثناء الكتابة
- استبدال `TextBox` التصفية في [`StaffAttendanceView.xaml`](../dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L281-L287) بـ `DatePicker` قياسي (مرتبط بخاصية `DateTime? FilterDateValue` أو `DateOnly?`) مع `FlowDirection="LeftToRight"` و`AutomationProperties.HelpText="التاريخ بصيغة dd/MM/yyyy"` (نفس نمط `TeacherWorkspaceView.xaml` و`DailyReportView.xaml`).
- مع الإبقاء على `FilterDate` النصي متزامناً (إن لزم لتوافق الاختبارات القائمة) بحيث:
  - لا يُمسح `Rows` ولا يُضبط `ErrorMessage` على مستوى `StateView` عند وجود نص جزئي غير مكتمل أثناء الكتابة.
  - يُكتفى بعرض `FilterDateError` تحت حقل التاريخ فقط، ويبقى الجدول معروضاً حتى يصبح التاريخ صالحاً أو يُفرَّغ.

#### المهمة 1.3 — إصلاح العيوب البصرية في الجدول والبطاقات
- **عمود «التوقيت» ([`StaffAttendanceView.xaml` L420-L427](../dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L420-L427)):**
  - رفع العرض إلى `Width="165"` (أو `MinWidth="150"` نسبي) وإضافة `TextWrapping="Wrap"` و`ToolTip="{Binding TimeText}"` داخل `TextBlock` مع استخدام `"\n"` أو `", "` داخل `FlowDirection="LeftToRight"` (بدلاً من `، ` العربية داخل LTR التي تشوّه الترتيب وتسبّب الاقتطاع المزدوج).
- **عمود «الأستاذ(ة)» ([L372-L377](../dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L372-L377)):**
  - إضافة `Visibility="{Binding NotesText, Converter={StaticResource Ui.NullOrEmptyToVisibility}}"` و`TextTrimming="CharacterEllipsis"` و`ToolTip="{Binding NotesText}"` لـ `TextBlock` الملاحظات حتى يتوسّط اسم الأستاذ عمودياً عند غياب الملاحظات.
- **إطار شارة «تأخر» ([L394-L406](../dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L394-L406)):**
  - إضافة `<Setter TargetName="TypeBadge" Property="BorderBrush" Value="{DynamicResource Pencil.Warning}" />` داخل `DataTrigger` الخاص بـ `IsLate="True"` (أو تبديل `Style` بالكامل بين `Ui.Chip.Danger` و`Ui.Chip.Warning`).
- **عمود «الأقسام المتضررة» ([L438-L445](../dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L438-L445)):**
  - ضبط `FlowDirection="LeftToRight"` و`TextAlignment="Right"` (أو عرض الأقسام كشارات متناسقة) وتوحيد التسمية مع معاينة الأثر ([L223](../dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L223)) على **«الأقسام المتضررة»**.
- **محاذاة رؤوس الأعمدة:**
  - إضافة `HeaderStyle` مُوسَّط للأعمدة المُوسَّطة (`#`، `التاريخ`، `النوع`، `التوقيت`، `الإجراءات`) وفق قاعدة `ux-rules.md` («Header alignment matches its column»).
- **البطاقات الإحصائية ([L48-L69](../dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L48-L69)):**
  - استبدال `UniformGrid` ذي الهوامش غير المتساوية بـ `Grid` بأعمدة `*, 12, *, 12, *` لتتساوى البطاقات الثلاث بالبكسل.
  - إضافة `public const string Clock = "\uE823";` إلى [`Icons.cs`](../dotnet/src/Pencil2.UI/Icons.cs) واستخدامها لبطاقة «سجلات تأخر شهر …» بدلاً من `Icons.Calendar`.
- **تنظيف رموز التصميم والشرائح المكررة:**
  - إزالة شارة `RangeText` المكررة من شريط التصفية ([L304-L310](../dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L304-L310)) لأن `PagerControl` يعرضها أسفل الصفحة.
  - استبدال `CornerRadius="4"` في [L194](../dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L194) بـ `{DynamicResource Pencil.RadiusSm}` وإضافة `BorderBrush="{DynamicResource Pencil.Warning}" BorderThickness="1"`.
  - إضافة `BorderBrush="{DynamicResource Pencil.Warning}"` لبطاقة ملخص الأثر في [L220](../dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L220).

#### المهمة 1.4 — إصلاح الأعطال السلوكية والمنطقية في `StaffAttendanceViewModel`
1. **إعادة تحميل `TeacherOptions` عند `EditRow` و`ResetForm`:**
   - الاحتفاظ بنسخة كاملة `_allTeacherOptions` محمّلة مع `LoadOptionsAsync`؛ فعند تصفير `SubjectFilter` في `EditRow` أو `ResetForm` تُستعاد القائمة الكاملة فوراً دون طلب شبكة/قاعدة بيانات إضافي ودون بقاء قائمة مادة سابقة.
2. **حساب `offset` بعد تصحيح `Page` في `QueryPageAsync` ([L1549-L1563](../dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs#L1549-L1563)):**
   - تحديث `Total` و`TotalPages` وتصحيح `Page = Math.Min(Page, TotalPages)` **قبل** حساب `offset` وبناء `StaffAttendanceGridRow` حتى يبقى ترقيم `#` صحيحاً بعد حذف آخر عنصر في الصفحة.
3. **فصل `IsLoadingList` عن `IsSaving` وطلب تأكيد الحذف قبل `Busy`:**
   - ربط `StateView.IsBusy` بخاصية `IsLoadingList` بدلاً من `IsBusy` العام.
   - في `DeleteRowCommand`: تنفيذ `_messages.ConfirmAsync` أولاً خارج `BeginBusy()`، ثم تفعيل التحميل/الحفظ فقط إذا أكّد المستخدم الحذف.
   - في `SaveAsync`: تنفيذ التحقق المحلي من المدخلات قبل دخول `IsSaving = true` لمنع وميض الحالة والأزرار عند وجود خطأ إدخال.
4. **احترام السنوات الدراسية المغلقة (`IAcademicWriteGuard`):**
   - حقن `IAcademicWriteGuard? guard = null` اختيارياً في مُنشئ `StaffAttendanceViewModel` (بنفس نمط `DailyAbsencesViewModel`).
   - إضافة `IsReadOnlyYear` و`ReadOnlyReason`، وحساب `CanWrite` كـ:
     `AccessPolicy.IsAllowed(_actor.Current, Capability.StaffWrite) && !IsReadOnlyYear`.
   - عرض `<ui:InfoBar Severity="Info" Message="{Binding ReadOnlyReason}" ... />` في أعلى الصفحة عند تفعيل القراءة فقط لسنة مغلقة.

**بوابة التحقق للمرحلة 1:**
- `dotnet test dotnet/tests/Pencil2.App.Tests --filter "FullyQualifiedName~StaffAttendanceViewModelTests|FullyQualifiedName~XamlDesignRulesTests|FullyQualifiedName~DateRangePicker"`

---

### المرحلة 2 (P1): تحسين التخطيط، النموذج السياقي، التصفية، وإمكانية الوصول
**الهدف:** التخلص من الفراغ السفلي والتمرير المزدوج، وتقديم تجربة إدخال وبحث سريعة ومتوافقة مع `ux-rules.md`.

#### المهمة 2.1 — إعادة هيكلة تخطيط الصفحة وإزالة التمرير المزدوج
- إزالة `<ScrollViewer>` المحيط بـ `Grid` الرئيسي في [`StaffAttendanceView.xaml`](../dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L37) وجعل `Grid` يعتمد:
  - Row 0 (`Auto`): البطاقات الإحصائية الثلاث.
  - Row 1 (`Auto`): أشرطة التنبيه (`ReadOnlyReason` / `NoTimetable`).
  - Row 2 (`Auto`): بطاقة النموذج القابلة للطي (`IsFormExpanded`).
  - Row 3 (`Auto`): شريط التصفية.
  - Row 4 (`*`): بطاقة سجل الحضور والغياب بدون `MaxHeight="420"` (مع `MinHeight="220"` فقط).
- في `PageScaffold.Actions` ([L11-L24](../dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L11-L24))، ترتيب الأزرار وفق `ux-rules.md` (الثانوي أولاً ثم الرئيسي في أقصى اليسار في RTL):
  1. زر `تحديث` (`Ui.Button.Toolbar`).
  2. زر `تسجيل غياب أو تأخر` (`Ui.Button.Primary` بأيقونة `Icons.Add`، يُخفى عند `!CanWrite`) يبدّل `IsFormExpanded` ويركّز تلقائياً على حقل الأستاذ عند الفتح.

#### المهمة 2.2 — تحويل النموذج إلى نموذج سياقي مضغوط وواضح في وضع التعديل
- **تخطيط سياقي من سطرين:**
  - **السطر 1 (4 أعمدة متناسبة):**
    1. `النوع *` (`غياب` / `تأخر` — يُفضّل `ComboBox` أو أزرار تبديل واضحة).
    2. `المادة` (فلتر اختياري للأساتذة).
    3. `الأستاذ(ة) *` باستخدام `ui:LookupPicker` (بحث مرن بالعربية والفرنسية).
    4. **الخانة السياقية:**
       - عند `IsAbsence`: تعرض `فترة الغياب` (`يوم كامل` / `صباحاً` / `مساءً`).
       - عند `IsLate`: تختفي `فترة الغياب` وتظهر خانة مقسمة لـ `وقت الوصول *` (`08:30`) و`مدة التأخر (دقيقة) *` (`1–480`) كحقلي `ui:FormField` منفصلين يقبل كل منهما `Error` خاصاً به!
  - **السطر 2:**
    1. `DateRangePicker` بعرض عمودين، وعنوان `FormField` مرتبط بخاصية ديناميكية `DateFieldLabel` (`"من تاريخ إلى تاريخ"` عند `CanEditRange`، و`"التاريخ"` عند `!CanEditRange`).
    2. `السبب` (عمود 1).
    3. `ملاحظات` (عمود 1، ارتفاع مدمج `MinHeight="28"` بدل `Height="48"` بعرض 4 أعمدة).
- **وضوح وضع التعديل (`IsEditing`):**
  - تفعيل `ui:Selection.IsSelected="{Binding IsEditing}"` على بطاقة النموذج (يمنحها حدود `Pencil.Primary` وخلفية `Pencil.PrimaryMist` تلقائياً في الوضعين الفاتح والداكن من `Components.xaml`).
  - عرض شارة حالة `وضع التعديل` بجانب عنوان النموذج، وتغيير نص زر الحفظ إلى `SaveButtonText` (`"حفظ"` للإضافة، `"حفظ التعديلات"` للتعديل).
  - إضافة خاصية `IsBeingEdited` على `StaffAttendanceGridRow` (أو مقارنة `EditingId`) لتمييز الصف الجاري تعديله في الجدول بشارة صغيرة أو تمييز غير لوني.
  - محاذاة صف أزرار النموذج إلى الطرف النهائي (`HorizontalAlignment="Right"` في RTL = اليسار بصرياً): زر `إلغاء التعديل` (مع `ui:FocusRecovery.FallbackTarget`) ثم زر الحفظ الرئيسي.
- **التحقق على مستوى كل حقل (`FormField.Error`):**
  - إضافة خصائص خطأ حقلية: `TeacherError`, `DateError`, `ArrivalTimeError`, `LateMinutesError`, `AcknowledgeError`.
  - ربطها بـ `Error="{Binding ...}"` على كل `ui:FormField`، مع إظهار `InfoBar Danger` أعلى النموذج فقط للأخطاء العامة من الخدمة أو عند وجود أكثر من خطأ واحد، ونقل التركيز إلى أول حقل غير صالح عند فشل الحفظ.

#### المهمة 2.3 — إثراء التصفية وفصل حالات الفراغ
- إضافة تصفية السجل في شريط الفلاتر:
  - `النوع` (`كل الأنواع` / `غياب` / `تأخر`).
  - `الأستاذ(ة)` (`SearchBox` للبحث الفوري بالاسم أو `LookupPicker` اختياري).
  - `التاريخ` (`DatePicker` مع زر مسح سريع، أو خيار نطاق `من` / `إلى` مع الإبقاء على بساطة الشريط).
  - إظهار زر `مسح التصفية` فقط عندما `HasActiveFilters == true`.
- **فصل حالتي `StateView` (`EmptyTitle` / `EmptyText` / `EmptyAction`):**
  - عند `HasActiveFilters == true`: «لا توجد سجلات مطابقة للتصفية» + زر «مسح التصفية».
  - عند `HasActiveFilters == false` (لا توجد بيانات في السنة بعد): «لا توجد سجلات حضور وغياب في هذه السنة بعد» + زر «تسجيل غياب أو تأخر» (عند `CanWrite`).

#### المهمة 2.4 — الاختصارات، النسخ، وإمكانية الوصول
- تحويل أعمدة `التاريخ`، `المادة`، `الفترة`، `السبب` إلى `DataGridTextColumn` مع `ElementStyle` المناسب لدعم النسخ (`Ctrl+C`) وتحسين شجرة UIA.
- إضافة `UserControl.InputBindings`:
  - `F5` → `RefreshCommand`.
  - `Ctrl+S` → `SaveCommand` (عندما يكون النموذج مفتوحاً).
  - `Escape` → `CancelEditCommand` (في وضع التعديل).
- استخدام `LiveAnnouncer.Announce` لإعلان نتائج التصفية وحفظ/تعديل السجلات لقارئات الشاشة دون إزعاج عند كل حرف.

**بوابة التحقق للمرحلة 2:**
- إضافة `StaffAttendanceView` إلى [`ViewSmokeTests.cs`](../dotnet/tests/Pencil2.App.Tests/Theming/ViewSmokeTests.cs) للوضعين الفاتح والداكن.
- `dotnet test dotnet/tests/Pencil2.App.Tests --filter "FullyQualifiedName~StaffAttendance|FullyQualifiedName~ViewSmokeTests|FullyQualifiedName~XamlDesignRulesTests|FullyQualifiedName~TokenParityTests|FullyQualifiedName~ContrastTests"`

---

### المرحلة 3 (P1/P2): تحسين الأداء في طبقة الخدمة والمستودع
**الهدف:** القضاء على عنق الزجاجة N+1 في جدول الحصص والترقيم في الذاكرة واستعلامات الإحصائيات المتعددة.

#### المهمة 3.1 — القضاء على N+1 في قراءة جدول الحصص
- **في [`StaffTimetable.cs`](../dotnet/src/Pencil2.Application/Staff/StaffTimetable.cs):**
  - إضافة دالة ذات تطبيق افتراضي (أو عضو جديد في `IStaffTimetableReader` مع تحديث التنفيذات المحدودة في المشروع):
    ```csharp
    Task<IReadOnlyDictionary<TeacherIdentity, IReadOnlyList<StaffLesson>>> GetTeachersLessonsBatchAsync(
        IReadOnlyCollection<TeacherIdentity> teachers,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default);
    ```
- **في [`JsonStaffTimetableReader.cs`](../dotnet/src/Pencil2.Infrastructure/Repositories/JsonStaffTimetableReader.cs):**
  - قراءة صف `timetable_data` **مرة واحدة**، وفك تشفير `TimetableDocument` (أو الـ `JsonElement` القديم) **مرة واحدة**، ثم حل مفاتيح جميع أساتذة الصفحة في الذاكرة وإرجاع القاموس.
- **في [`StaffAttendanceService.cs`](../dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs#L251-L281):**
  - جمع `Distinct` من `(record.TeacherId, record.TeacherName)` لصفوف الصفحة المعروضة فقط (≤ 20 صفاً) واستدعاء `GetTeachersLessonsBatchAsync` **مرة واحدة** قبل بناء `StaffAttendanceRow`.
  - **الأثر المتوقع:** خفض عمليات فتح `DbContext` + قراءة SQLite + `TimetableDocumentCodec.TryDecode` من **20 عملية** إلى **عملية واحدة** لكل صفحة.

#### المهمة 3.2 — الترقيم الحقيقي في SQLite وتوسيع فلتر الاستعلام
- **في [`StaffPorts.cs`](../dotnet/src/Pencil2.Application/Staff/StaffPorts.cs#L64-L105):**
  - إضافة معامل اختياري `string? TeacherQuery = null` إلى `StaffAttendanceEntryFilter` (بقيمة افتراضية `null` للحفاظ على توافق كل المستدعين الحاليين مثل `DailyReportService` و`CompensationService`).
  - إضافة سجل `StaffAttendanceRecordPage(int Total, IReadOnlyList<StaffAttendanceRecord> Records)` ودالة `QueryPageAsync(StaffAttendanceEntryFilter filter, CancellationToken ct = default)` إلى `IStaffAttendanceRepository` (مع الإبقاء على `QueryAsync` للمستدعين غير المرقّمين مثل `DailyReportService` و`CompensationService`).
- **في [`EfStaffAttendanceRepository.cs`](../dotnet/src/Pencil2.Infrastructure/Repositories/EfStaffAttendanceRepository.cs#L232-L258):**
  - بناء استعلام مشترك `ApplyFilter(IQueryable<StaffAttendanceRecord>, StaffAttendanceEntryFilter)`.
  - تنفيذ `QueryPageAsync` عبر `CountAsync` ثم `OrderByDescending(...).Skip(start).Take(pageSize).ToListAsync(ct)` داخل SQLite.
  - تطبيق فلتر `TeacherQuery` (مقارنة مطبّعة بالعربية أو `EF.Functions.Like` / تصفية آمنة عند توفرها).
- **في [`StaffAttendanceService.cs`](../dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs#L251-L281):**
  - استدعاء `_repo.QueryPageAsync(filter, ct)` بدلاً من تحميل كل صفوف السنة ثم قصّها بالذاكرة.

#### المهمة 3.3 — دمج استعلامات الإحصائيات ومنع التحميل المزدوج للأساتذة
- **في [`EfStaffAttendanceRepository.GetStatsAsync`](../dotnet/src/Pencil2.Infrastructure/Repositories/EfStaffAttendanceRepository.cs#L268-L287):**
  - حساب `DateOnly monthStart = new(today.Year, today.Month, 1);` و`DateOnly nextMonthStart = monthStart.AddMonths(1);`.
  - دمج الاستعلامات الثلاثة في استعلام تجميعي واحد (`GroupBy(_ => 1).Select(...)`) يستخدم مقارنة النطاق `r.AttendanceDate >= monthStart && r.AttendanceDate < nextMonthStart` للاستفادة من الفهرس `(SchoolYear, AttendanceDate)`.
- **في `LoadOptionsAsync` ([`StaffAttendanceViewModel.cs` L967-L972](../dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs#L967-L972)):**
  - جلب `TeacherOptions` مرة واحدة (أو اشتقاق `SubjectOptions` منها مباشرة) بدلاً من استدعاء `GetSubjectOptionsAsync` + `GetTeacherOptionsAsync` اللتين تقرآن جدول الأساتذة وتفرزانه مرتين.

**بوابة التحقق للمرحلة 3:**
- `dotnet test dotnet/tests/Pencil2.Application.Tests --filter "FullyQualifiedName~StaffAttendance"`
- `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests --filter "FullyQualifiedName~StaffAttendance"`

---

### المرحلة 4 (P2): تفكيك الـ ViewModel وتنظيف البنية والتوثيق
**الهدف:** تقليص التعقيد الصياني في `StaffAttendanceViewModel.cs` وإزالة الكود الميت والاقتران المباشر.

#### المهمة 4.1 — تفكيك `StaffAttendanceViewModel.cs` (1,628 سطراً)
- تقسيم الملف إلى 4 ملفات `partial` واضحة المسؤولية (نفس نمط `TeacherWorkspaceViewModel` و`StudentMovementsViewModel` في المستودع):
  1. `StaffAttendanceViewModel.cs` — المُنشئ، التبعيات، دورة الحياة الموحدة (`InitializeOrRefreshAsync`)، الخصائص العامة (`SchoolYear`، `CanWrite`، `IsReadOnlyYear`)، و`Dispose`.
  2. `StaffAttendanceViewModel.Form.cs` — حالة النموذج، التحقق الحَقلي، الحفظ، `EditRow`، `ResetForm`، ودالة موحدة `NotifyFormPropertiesChanged()` بدلاً من تكرار 19 سطراً.
  3. `StaffAttendanceViewModel.Impact.cs` — استدعاء ومعالجة `PreviewAbsenceImpactAsync` و`ApplyImpact` و`ClearImpactData`.
  4. `StaffAttendanceViewModel.Registry.cs` — الفلاتر، الترقيم، الاستعلام، وبناء `StaffAttendanceGridRow`، وإحصائيات البطاقات.
- استبدال الخصائص الروتينية بـ `[ObservableProperty]` و`[NotifyPropertyChangedFor]` حيث يكون مناسباً دون كسر واجهة الـ ViewModel العامة.
- إزالة الإشعارات المزدوجة في `ErrorMessage` و`Total` و`ClearFiltersAsync` وتضييق `OnPropertyChanged` override بحيث يحدّث كل أمر فقط عند تغيّر الشروط التي تؤثر فيه فعلاً.

#### المهمة 4.2 — تنظيف الكود الميت والاقتران والنصوص الثابتة
- **إزالة الحقل الميت `_compensation`:** حذف الحقل والوسيط غير المستخدم من `StaffAttendanceViewModel` (مع التحقق من جميع مستدعيه في الاختبارات و`AppComposition`).
- **فك الاقتران بـ `StaffAttendanceService`:**
  - نقل `ReasonOptions` و`MedicalReasonValue` و`MedicalCertificateReason` إلى كلاس ساكن `StaffAttendanceReasons` في `Pencil2.Application.Staff` (مع الإبقاء على `public static` forwarding مؤقت في `StaffAttendanceService` إن كانت الاختبارات تستدعيه مباشرة لتفادي كسرها).
- **توطين النصوص المتبقية في [`Strings.resx`](../dotnet/src/Pencil2.App/Resources/Strings.resx):**
  - استبدال النصوص العربية الثابتة داخل `StaffAttendanceViewModel` (`$"{from}–{to} من {Total}"` في [L756](../dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs#L756) و`"حذف السجل"` في [L1395](../dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs#L1395)) بمفاتيح `ILocalizer`.
  - إضافة مفاتيح `StaffAttendance.SaveChanges`، `StaffAttendance.DateLabelSingle`، `StaffAttendance.DateLabelRange`، `StaffAttendance.EmptyNoDataTitle`، `StaffAttendance.EmptyNoDataText`، `StaffAttendance.EmptyFilteredTitle`، `StaffAttendance.EmptyFilteredText`.

#### المهمة 4.3 — تحديث ملفات `README.md` والاختبارات النهائية
- تحديث `dotnet/src/Pencil2.App/Staff/README.md`، `dotnet/src/Pencil2.App/Staff/Views/README.md`، و`dotnet/src/Pencil2.UI/Controls/README.md` لتعكس العقود الجديدة بدقة (مثل `dd/MM/yyyy` و`DebounceMs = 150` وتقسيم الملفات و`IAcademicWriteGuard`).

**بوابة التحقق للمرحلة 4 (التحقق الكامل):**
```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests --filter "FullyQualifiedName~StaffAttendance"
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests --filter "FullyQualifiedName~StaffAttendance"
dotnet test dotnet/tests/Pencil2.App.Tests --filter "FullyQualifiedName~StaffAttendance|FullyQualifiedName~DateRangePicker|FullyQualifiedName~ViewSmokeTests|FullyQualifiedName~XamlDesignRulesTests|FullyQualifiedName~TokenParityTests|FullyQualifiedName~ContrastTests"
```

---

## 5. قائمة التحقق اليدوي والبصري (Acceptance Checklist)

قبل إغلاق العمل، يُفحص التطبيق عملياً في الوضعين **الفاتح والداكن** (وعند مقياس 100% و125% وعرض النافذة الأدنى):

- [ ] عمود «التوقيت» يعرض الفترات الزمنية كاملة دون أي اقتطاع من الطرفين ومع `ToolTip`.
- [ ] التواريخ في النموذج (`DateRangePicker`) والتصفية والجدول ومعاينة الأثر ومربع تأكيد الحذف كلها بصيغة `dd/MM/yyyy`.
- [ ] إدخال `05/11/2026` يُحفظ ويُسترجع كـ **5 نوفمبر 2026** (وليس 11 ماي).
- [ ] كتابة نص جزئي أو استخدام `DatePicker` في التصفية لا يُفرّغ الجدول ولا يظهر شاشة خطأ عامة.
- [ ] شارة «تأخر» تظهر بخلفية ونص وإطار برتقالي (`Pencil.Warning`) متناسق في الوضعين الفاتح والداكن.
- [ ] الصفوف التي لا تحتوي على ملاحظات يظهر فيها اسم الأستاذ متوسّطاً عمودياً دون فراغ أسفله.
- [ ] البطاقات الإحصائية الثلاث متساوية العرض، وبطاقة التأخر تعرض أيقونة ساعة.
- [ ] الجدول يمتد ليملأ كامل الجزء السفلي من الشاشة دون فراغ رمادي ودون تمرير عمودي مزدوج.
- [ ] تبديل النوع بين «غياب» و«تأخر» يبدّل الحقول السياقية بسلاسة ويحدّث عنوان حقل التاريخ.
- [ ] الضغط على «تعديل» يفتح النموذج ويميّز البطاقة والصف الجاري تعديله ويغيّر زر الحفظ إلى «حفظ التعديلات»، ويستعيد قائمة الأساتذة كاملة حتى لو كانت مصفّاة بمادة سابقاً.
- [ ] الضغط على «حذف» يبقي الجدول ظاهراً خلف مربع التأكيد، وعند حذف آخر سجل في الصفحة 2 يعود ترقيم الصفحة 1 إلى `#1..#20`.
- [ ] عند اختيار سنة دراسية مغلقة في الشريط العلوي، يظهر تنبيه القراءة فقط وتُعطّل/تُخفى أدوات الإضافة والتعديل والحذف.
- [ ] الاختصارات (`F5`، `Ctrl+S`، `Esc`) والنسخ من الجدول (`Ctrl+C`) والتنقل بـ `Tab` تعمل دون فقدان التركيز.

---

## 6. المخاطر ونقاط الحذر

| المخاطرة | أثرها المحتمل | الإجراء الوقائي |
| :--- | :--- | :--- |
| اختبارات حالية تمرّر تواريخ `yyyy-MM-dd` إلى `StaffAttendanceViewModel` | فشل اختبارات وحدة قديمة عند التحول إلى `dd/MM/yyyy` | قبول `yyyy-MM-dd` ضمن قائمة `TryParseExact` بجانب `dd/MM/yyyy` للإدخال، وتحديث تأكيدات العرض في `StaffAttendanceViewModelTests` بشكل متعمّد وواضح. |
| كسر مستدعي `IStaffTimetableReader` أو الاختبارات الوهمية (`FakeTimetableReader`) | أخطاء ترجمة في `Compensation` أو `DailyReport` أو الاختبارات | إضافة تنفيذ افتراضي لـ `GetTeachersLessonsBatchAsync` داخل واجهة `IStaffTimetableReader` يلتف حول `GetTeacherLessonsAsync`، وتجاوزه بتطبيق مجمّع فعلي في `JsonStaffTimetableReader`. |
| كسر استدعاءات `IStaffAttendanceRepository` من `DailyReportService` و`CompensationService` | أخطاء ترجمة أو تغيير سلوك غير مقصود | الإبقاء على `QueryAsync` كما هو وإضافة `QueryPageAsync` الجديدة لصفحة السجل المرقّم، وجعل `TeacherQuery = null` اختيارياً في `StaffAttendanceEntryFilter`. |
| تراجع الأداء أو تعارض التركيز عند إدخال `LookupPicker` | صعوبة التنقل بلوحة المفاتيح | إعادة استخدام `LookupPicker` المختبر مسبقاً في `Pencil2.UI` والتحقق من `Tab`/`Enter`/`Escape` و`FocusRecovery` ضمن الاختبارات. |
