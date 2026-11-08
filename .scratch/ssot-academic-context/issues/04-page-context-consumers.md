# 04 — ربط مستهلكي الصفحات بسنة الجلسة والسلك

Status: ready-for-agent
Type: task
Blocked by: 02, 03

## التنفيذ

- اربط StudentsStatus وStudentMovements وStudentFiles وGradesSheets
  وGradesResults بمزوّد السنة والسلك الحالي عبر التفعيل/الحقن الموجود.
- أزل افتراض `Qualifiant` من نتائج النقط. راجع صفحات الغياب والتحليل
  والمراسلات التي تقرأ المزوّد لكن ما زالت تسمح بإدخال سنة مستقلة.
- استبدل حقول نطاق السنة/السلك القابلة للتحرير بعرض سياق الشريط مع الحفاظ
  على فلاتر القسم والمادة والدورة والبحث. غيّر copy فقط عند الحاجة وبالعربية
  والفرنسية وفق موارد المشروع.
- راجع تهيئة StudentEditor من الجلسة للإنشاء/اختيار السجلات. حافظ على سنة
  السجل عند التحرير ولا تجعل تحرير السنة منفذًا لتغيير نطاق الصفحة.
- عدّل صفحات ExamsSchedule وReports غير المتاحة بحيث تكون جاهزة للسياق
  الصحيح عند تفعيلها، دون توفير adapters وهمية أو تغيير availability.
- StaffSchoolYearAdapter يقرأ الحالة نفسها؛ أبقه ما لم يتطلب الإصلاح خلافه.

## القبول

- الصفحات المفعّلة تبدأ بسياق الشريط دون إدخال نصي للسنة/السلك وتحدّثه بعد
  تبديل الشريط. تظهر حالة فارغة مفهومة عند غياب بيانات السنة المختارة.
- حالات التحرير والتحميل المتأخر لا تحفظ بيانات قديمة تحت سنة جديدة.

## Comments

النسخة المحلية للعرض أو لسنة سجل ليست عيبًا بحد ذاتها؛ امنع اختلاف مصدر الاختيار.
## Implementation
- **Page Context Consumers**: `StudentsStatusViewModel`, `StudentMovementsViewModel`, `StudentFilesViewModel`, `GradesSheetsViewModel`, and `GradesResultsViewModel` resolve scope through `ISchoolYearProvider` and `ICycleProvider` during activation.
- **Default Cycle Cleanup**: Removed hardcoded `Qualifiant` fallback from `GradesResultsViewModel`, preserving user/session cycle binding.
- **Dormant Views Alignment**: `ExamsScheduleView.xaml` and `ReportsView.xaml` updated with `IsReadOnly="True"` on cycle/year filters to eliminate independent filter divergence while preserving view models for activation.
- **Student Editor Protection**: `StudentEditorViewModel` retains record academic year on edit, preventing unauthorized scope drifting.
- **Verification**: `GradesResultsViewModelTests`, `StudentsStatusViewModelTests`, `StudentEditorValidationTests`, and `NavigationContextRefreshTests` verify page activation and context synchronization across navigation.
- **Parent regression review**: Grade views notify their bound year/cycle or filter after asynchronous activation; focused tests cover loaded scope and these notifications. Dormant exams/reports activation also notifies its bound fields.
