# وثيقة التصميم والتنفيذ: متوسط السن حسب المستوى ورصد التلاميذ في حالة خطر (تجاوز السن / التكرار)

- **الحالة:** جاهز للمراجعة والتنفيذ
- **التاريخ:** 2026-11-28
- **النطاق:** `Pencil2.Domain` · `Pencil2.Application` · `Pencil2.Infrastructure` · `Pencil2.App`
- **المرجع اللغوي:** المصطلحات المعتمدة في [`GLOSSARY.md`](../../GLOSSARY.md)

---

## 1. الهدف والملخص

إضافة منظومة موحّدة لحساب **متوسط السن حسب المستوى التعليمي** ورصد **التلاميذ في حالة خطر بسبب تجاوز السن المعياري للمستوى أو التكرار المتعدد**، انطلاقاً من مصدر حقيقة واحد (Single Source of Truth) يغذي جميع واجهات التطبيق وتقاريره مع التمييز الصريح بين مفهومين مستقلين:

1. **العمر المعياري للمستوى التعليمي (Expected Age per Education Level):** المرجع البيداغوجي لقياس التأخر الدراسي وتجاوز السن حسب المستوى (`1AP=6 .. 6AP=11`، `1AC=12 .. 3AC=14`، `TC=15، 1BAC=16، 2BAC=17`).
2. **السن الإلزامي للتمدرس (`CompulsorySchoolingMaxAge = 16` سنة — القانون الإطار 51.17):** المرجع القانوني الذي يقرر ما إذا كان الطفل/التلميذ **ملزماً قانوناً بالبقاء في المدرسة** (`≤ 16 سنة`) أم تجاوز سن التمدرس الإلزامي (`> 16 سنة`).

### ما تنجزه المنظومة
1. **موحّد مستويات تعليمية مركزي (`EducationLevelStageResolver`)**: يوحّد أسماء مسار العربية (`MassarTemplateMatcher.NormalizeLevel`)، ورموز الثانوي التأهيلي الكاملة (`QualifiantLevels` — 41 رمزاً)، والمستويات المشتقة من جدول الأقسام (`ISectionLevelProvider`) في مفاتيح مستوى معيارية (`1AP..6AP`, `1AC..3AC`, `TC`, `1BAC`, `2BAC`) تُستخدم بالتطابق للبيانات الحالية والتاريخية.
2. **لوحة القيادة (`Dashboard`)**: استبدال القواعد الثابتة الحالية (`maxNormalAge = 16` و`DetermineLegalStatus`) بحسابات ديناميكية مرتبطة بتاريخ مرجعي ثابت لكل سنة بيانات (`Y-12-31`) وسياسة الأعمار المعيارية + إشارة السن الإلزامي (`≤ 16 سنة`)، مع تصنيف كل تلميذ وفق مستواه أولاً قبل التجميع العمري، وبطاقة تفاعلية قابلة للنقر للانتقال إلى لائحة التلاميذ.
3. **محرك الخطر (`StudentRiskEngine`) وملف التلميذ (`StudentProfile`)**: دمج معيار مستقل جديد (`AGE`) في **الطبقة الأولى (`RiskLayer1`)** يجمع بين الفارق العمري والتكرار المرصود (حتى عند غياب تاريخ الازدياد)، دون أي تعديل على أوزان المحاور الستة في الطبقة الثانية (`RiskLayer2`).
4. **لائحة التلاميذ (`StudentsList`) والتصدير**: استقبال معاملات التنقل عبر `INavigationTarget`، وإضافة فلتر «خطر السن / التكرار» وعمود «السن (+الفارق) / التكرار / السن الإلزامي»، وتصدير النتائج المفلترة بصيغتي **Excel (ClosedXML)** و**PDF (QuestPDF)** لخلايا اليقظة التربوية.
5. **الإعدادات (`Settings`)**: تخصيص الأعمار المعيارية وعتبات الخطر/الحرج وعتبات التكرار لكل **سلك تعليمي** مع تحقق صارم عند حدود الحفظ (`SettingsMinService.SetAsync`) وزر استعادة القيم الافتراضية.

---

## 2. القرارات التصميمية والقيود المعمارية المعتمدة

1. **الفئة المؤهلة (`StudentStatus.Active` فقط):**
   - توافقاً مع [`StudentDashboardQuery.IsActiveStudent`](../../dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs)، تُعتمد سجلات **`StudentStatus.Active` فقط** كمتمدرسين فعلياً في حساب متوسط السن وقائمة خطر السن والتكرار التاريخي (تُستبعد `TransferredIn`، `NotEnrolled`، `Dropout`، `Expelled`، `Inactive` لأن الوافد الملتحق يُحوَّل إلى `Active`).
2. **تاريخ المرجع لحساب السن (`Y-12-31`):**
   - لكل **سنة بيانات** `Y / Y+1` يُحسب السن بتاريخ **31 دجنبر من سنة البداية (`Y-12-31`)** وفق المعيار الإحصائي المغربي (مسار)، لضمان ثبات النتائج حتى في السنوات الدراسية السابقة.
   - تُستبعد تواريخ الازدياد الناقصة أو المستقبلية (`BirthDate is null || BirthDate > referenceDate`) من مقام المتوسط وتُحسب في عدّاد `InvalidOrMissingBirthDateCount` (لتجنب إرجاع `StudentAge.AgeAt` للقيمة `0`).
3. **الفصل الصريح بين «السن الإلزامي للتمدرس (16 سنة)» و«تجاوز السن المعياري للمستوى»:**
   - **السن الإلزامي (`≤ 16 سنة`):** يعني أن التلميذ يجب قانونياً أن يكون في المدرسة. إذا كان تلميذ `≤ 16 سنة` وفي حالة خطر/حرج (مثلاً عمره 15 سنة في الأولى إعدادي بفارق `+3`) فإنه يكتسي **أولوية احتفاظ ومواكبة قصوى** لخلية اليقظة التربوية لضمان عدم انقطاعه قبل 16 سنة.
   - **تجاوز السن الإلزامي (`> 16 سنة`):** لا يُعتبر بحد ذاته خطأً أو خطراً إذا كان مطابقاً للمستوى (مثلاً تلميذ عمره 17 سنة في الثانية بكالوريا = «عادي ضمن العمر المعياري · فوق سن التمدرس الإلزامي»)، لكنه يرفع هشاشة الاستمرارية إذا ترافق مع تأخر في الإعدادي أو الجذع المشترك.
4. **نطاق التكرار المرصود وإعادة الحساب عند تعديل السياسة:**
   - يُحسب «التكرار المرصود» ضمن **نفس السلك التعليمي (`CycleCode`)** للسنوات السابقة فقط (`priorStartYear < targetStartYear`) وعلى السجلات `Active` فقط، مع توحيد المسالك داخل نفس المستوى (مثلاً الانتقال من `1BACSEF` إلى `1BACSH` يُحتسب تكراراً لمستوى `1BAC`). بينما يعكس **الفارق العمري** تلقائياً أي تأخر تراكمي من سلك أدنى.
   - تُطبَّق السياسة ديناميكياً وقت القراءة على السنة الحالية والسنوات السابقة معاً، وتُشتق عناوين الأعمدة والشارات في الواجهة وملفات التصدير ديناميكياً من `LevelAgePolicy` المطبّقة.
5. **توافق الاختبارات الذهبية (`RiskParityTests`):**
   - خاصية `AgeOverLevel` في `RiskInputs` اختيارية (`null` افتراضياً)، فلا تتأثر أي من الحالات الـ 72 في [`riskParityTests.cs`](../../dotnet/tests/Pencil2.Application.Tests/Golden/riskParityTests.cs).

---

## 3. المعمارية وتدفق البيانات

```mermaid
flowchart TD
    S["SettingsMinService (levelAgePolicies + Validation + SchoolSettingsWrite)"] --> Policy["LevelAgePolicy (Domain)"]
    Sec["ISectionLevelProvider (مشتق من جدول الأقسام)"] --> Res["EducationLevelStageResolver (Domain)"]
    DB["EfStudentRepository (سنة البيانات + السنوات السابقة Active في نفس السلك)"] --> Res
    Res --> Eval["StudentAgeRiskEvaluator (Domain Pure Logic)"]
    Policy --> Eval
    Eval --> Q["StudentAgeRiskQueryService (Application)"]
    Eval --> Prof["StudentProfileViewModel -> StudentRiskEngine (Layer 1: AGE)"]
    Q --> Dash["DashboardViewModel (تصنيف لكل تلميذ ثم تجميع AgeBucket)"]
    Q --> List["StudentsListViewModel (INavigationTarget + فلتر + عمود)"]
    Q --> Export["ClosedXml & QuestPDF Exporters (تتبع الفلاتر + عناوين ديناميكية)"]
    Dash -->|"INavigationTarget (year, cycle, canonicalLevel, ageRisk)"| List
    List -->|"فتح ملف التلميذ"| Prof
```

---

## 4. التصميم المفصل حسب الطبقات

### 4.1 طبقة المجال — `Pencil2.Domain`

#### `[NEW]` `dotnet/src/Pencil2.Domain/Students/EducationLevelStageResolver.cs`
موحّد مركزي واحد يحوّل أي تمثيل للمستوى أو القسم إلى مفتاح مستوى معياري مستقل عن المسلك/الخيار (`CanonicalLevelKey`):
* **المفاتيح المعيارية المعتمدة:**
  * الابتدائي: `1AP`, `2AP`, `3AP`, `4AP`, `5AP`, `6AP`
  * الثانوي الإعدادي: `1AC`, `2AC`, `3AC`
  * الثانوي التأهيلي: `TC`, `1BAC`, `2BAC`
* **ترتيب أولوية الاستخلاص (متطابق للحالي والتاريخي):**
  1. المستوى المشتق من جدول الأقسام (`sectionsDerived[section]` من `ISectionLevelProvider` لنفس السنة والسلك) إن وُجد.
  2. العمود المخزن `Student.Level` (رمز لاتيني أو اسم عربي ناتج عن `MassarTemplateMatcher.NormalizeLevel`).
  3. استنباط من `Student.Section` بعد إزالة رقم القسم اللاحق (`[-_\s]?\d+$`).
* **قواعد التطبيع (بترتيب صارم):**
  * تحويل الأرقام العربية إلى لاتينية، وتوحيد الهمزات (`أ/إ/آ` ← `ا`)، وتطبيع المسافات والشرطات.
  * **الإعدادي قبل الابتدائي** (لمنع تطابق `1APIC` مع `1AP`):
    * الرموز: `1APIC*` / `1AC*` / (`"1"` ضمن سلك إعدادي) ← `1AC` (وبالمثل لـ `2AC` و`3AC`).
    * الأسماء العربية: `الأولى/الثانية/الثالثة ... إعدادي` ← `1AC` / `2AC` / `3AC`.
  * **الابتدائي:** `1AP`..`6AP` (أو `"1"`..`"6"` ضمن سلك ابتدائي) أو `الأولى..السادسة ... ابتدائي` ← `1AP`..`6AP`.
  * **الثانوي التأهيلي (يغطي كامل رموز `QualifiantLevels` الـ 41 والأسماء العربية):**
    * أي رمز يبدأ بـ `TC` (`TC`, `TCS`, `TCSF`, `TCSA`, `TCL`, `TCLSH`, `TCTF`...) أو يحتوي `الجذع المشترك` ← `TC`.
    * أي رمز يبدأ بـ `1BAC` (`1BAC`, `1BACSEF`, `1BACSMF`, `1BACSEG`, `1BACECO`, `1BACSH`...) أو `الأولى ... (باكالوريا|بكالوريا|باك)` ← `1BAC`.
    * أي رمز يبدأ بـ `2BAC` (`2BAC`, `2BACSPF`, `2BACSVTF`, `2BACSGCF`, `2BACSHF`...) أو `الثانية ... (باكالوريا|بكالوريا|باك)` ← `2BAC`.
  * **الفشل الآمن (Fail Closed):** أي قيمة غير معروفة تعيد `null` (لا يُخمَّن عمر معياري ولا يُصدر إنذار خطر كاذب).
* **قاعدة المسالك والتكرار:** جميع مسالك/خيارات نفس السنة الدراسية تُطوى إلى نفس `CanonicalLevelKey`، لذا فإن إعادة التسجيل في نفس السنة الدراسية حتى مع تغيير المسلك تُعدّ تكراراً لنفس المستوى التعليمي.

#### `[NEW]` `dotnet/src/Pencil2.Domain/Students/LevelAgePolicy.cs`
```csharp
namespace Pencil2.Domain.Students;

public enum CompulsorySchoolingStatus
{
    Unknown = 0,
    /// <summary>Age <= CompulsorySchoolingMaxAge (16): legally required to be in school.</summary>
    WithinCompulsoryAge = 1,
    /// <summary>Age > CompulsorySchoolingMaxAge (16): past compulsory schooling age.</summary>
    PastCompulsoryAge = 2,
}

public sealed record LevelAgePolicy
{
    /// <summary>
    /// Statutory compulsory schooling upper age in Morocco (Framework Law 51.17: up to 16 years).
    /// A child/student at or below this age must legally remain in school.
    /// </summary>
    public const int DefaultCompulsorySchoolingMaxAge = 16;

    public int CompulsorySchoolingMaxAge { get; init; } = DefaultCompulsorySchoolingMaxAge;

    // عتبات الفارق العمري (سن التلميذ - العمر المعياري للمستوى)
    public int RiskGapYears { get; init; } = 2;
    public int CriticalGapYears { get; init; } = 3;

    // عتبات التكرار المرصود (تعمل أيضاً عند غياب تاريخ الازدياد)
    public int RepetitionRiskCount { get; init; } = 2;
    public int RepetitionCriticalCount { get; init; } = 3;
    public int CurrentLevelCriticalRepetitions { get; init; } = 2;

    public IReadOnlyDictionary<string, int> ExpectedAgesByLevel { get; init; } = DefaultExpectedAges;

    public static readonly IReadOnlyDictionary<string, int> DefaultExpectedAges =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["1AP"] = 6, ["2AP"] = 7, ["3AP"] = 8, ["4AP"] = 9, ["5AP"] = 10, ["6AP"] = 11,
            ["1AC"] = 12, ["2AC"] = 13, ["3AC"] = 14,
            ["TC"] = 15, ["1BAC"] = 16, ["2BAC"] = 17,
        };

    public static LevelAgePolicy Default { get; } = new();

    public bool TryGetExpectedAge(string? canonicalLevelKey, out int expectedAge) =>
        !string.IsNullOrWhiteSpace(canonicalLevelKey)
        && ExpectedAgesByLevel.TryGetValue(canonicalLevelKey.Trim(), out expectedAge);
}
```

#### `[MODIFY]` `dotnet/src/Pencil2.Domain/Students/Student.cs`
إضافة دالتين إلى `StudentAge`:
* `bool TryParseStartYear(string? schoolYear, out int startYear)`
* `DateOnly ReferenceDateForSchoolYear(string schoolYear)` → تعيد `new DateOnly(startYear, 12, 31)`.

#### `[NEW]` `dotnet/src/Pencil2.Domain/Students/StudentAgeRiskEvaluator.cs`
* نماذج التقييم والتجميع:
  ```csharp
  public sealed record PriorEnrollmentRecord(
      string SchoolYear,
      string? CanonicalLevelKey,
      StudentStatus Status);

  public sealed record StudentAgeEvaluation(
      string? CanonicalLevelKey,
      int? Age,
      bool HasValidBirthDate,
      int? ExpectedAge,
      int? AgeGap,
      CompulsorySchoolingStatus CompulsoryStatus,
      bool HistoryAvailable,
      int CurrentLevelRepetitions,
      int TotalObservedRepetitions,
      RiskLevel? AgeGapRiskLevel,
      RiskLevel? RepetitionRiskLevel,
      RiskLevel? FinalRiskLevel,
      string ReasonText);

  public sealed record LevelAgeSummary(
      string CanonicalLevelKey,
      int ActiveCount,
      int ValidAgeCount,
      int InvalidOrMissingBirthDateCount,
      int EvaluatedCount,
      int? ExpectedAge,
      double? AverageAge,
      int NormalCount,
      int RiskCount,
      int CriticalCount,
      int AtRiskWithinCompulsoryAgeCount,
      double RiskRatePercent);
  ```
* **قواعد التقييم الدقيقة (مشتركة بين الفوج والملف الشخصي):**
  1. **التأهل:** `status == StudentStatus.Active` فقط.
  2. **صلاحية تاريخ الازدياد:** `HasValidBirthDate = birthDate.HasValue && birthDate.Value <= referenceDate`.
  3. **وضعية السن الإلزامي للتمدرس:**
     * `!HasValidBirthDate` ← `CompulsorySchoolingStatus.Unknown`
     * `Age <= policy.CompulsorySchoolingMaxAge` (`≤ 16`) ← `WithinCompulsoryAge` («ضمن السن الإلزامي للتمدرس»)
     * `Age > policy.CompulsorySchoolingMaxAge` (`> 16`) ← `PastCompulsoryAge` («تجاوز سن التمدرس الإلزامي»)
  4. **إشارة الفارق العمري (`AgeGapRiskLevel`):**
     * إذا `!HasValidBirthDate` أو `ExpectedAge is null` ← `null`.
     * وإلا `AgeGap = Age - ExpectedAge`: `>= CriticalGapYears` ← `Critical`، `>= RiskGapYears` ← `Risk`، غير ذلك ← `Normal`.
  5. **إشارة التكرار المرصود (`RepetitionRiskLevel`):**
     * إذا `!HistoryAvailable` ← `null`.
     * تصفية السوابق: `priorStartYear < targetStartYear` و`Status == StudentStatus.Active` و`CanonicalLevelKey != null`.
     * `CurrentLevelRepetitions`: عدد السوابق المؤهلة المطابقة للمستوى المعياري الحالي.
     * `TotalObservedRepetitions`: مجموع التكرارات عبر مستويات السلك (مع إدراج السنة الحالية: $\sum_{\ell} \max(0, \text{count}(\ell) - 1)$).
     * التصنيف: `TotalObservedRepetitions >= RepetitionCriticalCount || CurrentLevelRepetitions >= CurrentLevelCriticalRepetitions` ← `Critical`؛ وإلا `TotalObservedRepetitions >= RepetitionRiskCount` ← `Risk`؛ غير ذلك ← `Normal`.
  6. **الدمج (Worst-Wins):**
     * `FinalRiskLevel` = الأعلى خطورة بين `AgeGapRiskLevel` و`RepetitionRiskLevel` (مع أخذ الإشارة المتوفرة حتى لو كانت الأخرى `null`).
  7. **المعدلات والمقامات:**
     * `AverageAge`: متوسط أعمار `ValidAgeCount` فقط (مقرب لرقم عشري واحد)، و`null` عند `ValidAgeCount == 0`.
     * `EvaluatedCount`: عدد النشطين الذين حصلوا على `FinalRiskLevel.HasValue`.
     * `RiskRatePercent = EvaluatedCount > 0 ? Math.Round((RiskCount + CriticalCount) * 100d / EvaluatedCount, 1, MidpointRounding.AwayFromZero) : 0`.
     * `AtRiskWithinCompulsoryAgeCount`: عدد التلاميذ في حالة `Risk` أو `Critical` الذين ما زالوا **ضمن السن الإلزامي (`≤ 16 سنة`)** (أولوية قصوى لخلية اليقظة لضمان إبقائهم في المدرسة).

#### `[MODIFY]` `dotnet/src/Pencil2.Domain/Profile/Risk.cs`
إضافة `RiskAgeInputs` وخاصية `AgeOverLevel` الاختيارية إلى `RiskInputs`:
```csharp
public sealed record RiskAgeInputs(
    int? Age,
    int? ExpectedAge,
    int? AgeGap,
    CompulsorySchoolingStatus CompulsoryStatus,
    bool HistoryAvailable,
    int CurrentLevelRepetitions,
    int TotalObservedRepetitions,
    RiskLevel? EvaluatedLevel,
    string Detail);
```

---

### 4.2 طبقة التطبيق — `Pencil2.Application`

#### `[MODIFY]` `dotnet/src/Pencil2.Application/Profile/StudentRiskEngine.cs`
* عند توفر `inputs.AgeOverLevel is { EvaluatedLevel: { } ageLevel } ageInput`:
  * إضافة المعيار إلى `Layer1.Criteria`:
    `new RiskCriterion("AGE", "تجاوز السن / التكرار", ageLevel, ageInput.Detail)`
  * ينعكس في `layer1Level = present.Max()` ثم `finalLevel = max(layer1Level, layer2Level)` مع إبقاء أوزان المحاور الستة (`A..F`) في `Layer2` دون تغيير.
  * عند `inputs.AgeOverLevel is null` لا يتغير أي مخرج (توافق 100% مع `RiskParityTests`).

#### `[MODIFY]` `dotnet/src/Pencil2.Application/SettingsMin/SettingsMinStores.cs` و `[NEW]` `LevelAgePolicyService.cs`
* إضافة المفتاح `AllowedSettingsKeys.LevelAgePolicies = "levelAgePolicies"`.
* **فرض التحقق عند حدود الحفظ في `SettingsMinService.SetAsync`:**
  * صلاحية `Capability.SchoolSettingsWrite` إلزامية.
  * تحقق من صحة JSON وقواعد `LevelAgePolicyValidator` (أعمار معيارية بين `5` و`25`، مفاتيح مستويات معيارية معروفة فقط، `CompulsorySchoolingMaxAge` بين `14` و`18` والافتراضي `16`، و`RiskGapYears >= 1`، و`CriticalGapYears > RiskGapYears`، و`RepetitionRiskCount >= 1`، و`RepetitionCriticalCount > RepetitionRiskCount`، و`CurrentLevelCriticalRepetitions >= 2`).
* `LevelAgePolicyService` توفر `GetForCycleAsync`, `SaveForCycleAsync`, `ResetForCycleAsync`.

#### `[MODIFY]` `dotnet/src/Pencil2.Application/Students/StudentPorts.cs`
إضافة الاستعلام الدفعي للسوابق:
```csharp
public sealed record StudentHistoricalEnrollment(
    string Code,
    string SchoolYear,
    string? Section,
    string Level,
    StudentStatus Status);

Task<IReadOnlyList<StudentHistoricalEnrollment>> ListPriorEnrollmentsByCodesAsync(
    IReadOnlyCollection<string> codes,
    string beforeSchoolYear,
    string cycleCode,
    CancellationToken ct = default);
```

#### `[MODIFY]` `dotnet/src/Pencil2.Application/Profile/StudentProfileQuery.cs`
* توسيع `ProfileEnrollment(string SchoolYear, string? Section, string Level, StudentStatus Status)`.
* حقن `ISectionLevelProvider?` و`LevelAgePolicyService?` (اختياريين) لحساب `StudentAgeEvaluation? AgeEvaluation` داخل `StudentProfileDto` بنفس `EducationLevelStageResolver` و`StudentAgeRiskEvaluator`، وبقطع زمني `priorStartYear < targetStartYear` وحالة `Active` فقط.

#### `[NEW]` `dotnet/src/Pencil2.Application/Students/StudentAgeRiskQueryService.cs`
* خدمة استعلام موحّدة (`[ReadOnlyOperation]`):
  * تجلب سياسة السلك من `LevelAgePolicyService`.
  * تجلب تلاميذ السنة (`ListByYearAsync`) والمستويات المشتقة (`ISectionLevelProvider`) وتصفّي `Status == StudentStatus.Active`.
  * تجلب السوابق في استعلام دفعي واحد (`ListPriorEnrollmentsByCodesAsync`) وتحل مستويات كل سنة سابقة عبر `ISectionLevelProvider` (مرة واحدة لكل سنة سابقة مميزة). عند فشل استعلام السوابق، تُكمل بتعيين `HistoryAvailable = false`.
  * تصنّف كل تلميذ وفق مستواه أولاً ثم تبني `AgeRiskCohortSnapshot` شاملاً:
    * `ByLevel` (`LevelAgeSummary`)
    * `ByStudentCode` (`StudentAgeEvaluation`)
    * `AtRiskStudents` (مرتباً: حرج ثم خطر، ثم الفارق العمري تنازلياً، ثم إجمالي التكرار تنازلياً، ثم ضمن السن الإلزامي، ثم أبجدياً)
    * `AllLevelsAgeBuckets` و`AgeBucketsByLevel` (بعدد `RiskCount` و`CriticalCount` المصنّف مسبقاً لكل خانة عمرية).

---

### 4.3 طبقة البنية التحتية — `Pencil2.Infrastructure`

#### `[MODIFY]` `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs`
* تنفيذ `ListPriorEnrollmentsByCodesAsync` بإسقاط خفيف `AsNoTracking()` للحقول `(Code, SchoolYear, Section, Level, Status)` فقط ضمن `CycleCode == cycleCode` و`Status == StudentStatus.Active`، مع تقسيم الدفعات إلى 400 رمز وتطبيق القطع الرقمي `priorStartYear < targetStartYear`.

#### `[NEW]` `dotnet/src/Pencil2.Infrastructure/Reporting/ClosedXmlAgeRiskExporter.cs`
* تصدير **Excel (.xlsx)** من اليمين إلى اليسار (RTL) يتبع **الصفوف المفلترة المرئية** ويأخذ `AgeRiskExportContext` (سنة الوثيقة، السلك، الفلاتر المطبّقة، و`LevelAgePolicy` المطبّقة):
  * **عناوين ديناميكية مستمدة من السياسة المطبّقة** (لا نصوص `+2`/`+3` ثابتة).
  * **ورقة 1 — ملخص المستويات:** المستوى، عدد المتمدرسين (`Active`)، ذوو تاريخ ازدياد صالح، ناقصو/غير صالح تاريخ الازدياد، العمر المعياري، متوسط السن الفعلي، حالات الخطر، الحالات الحرجة، **المعرضون للخطر ضمن السن الإلزامي (`≤ 16 سنة`)**، نسبة الخطر % (المقام = `EvaluatedCount`).
  * **ورقة 2 — لائحة التلاميذ المعرضين للخطر:** رمز مسار، الاسم الكامل، الجنس، المستوى، القسم، تاريخ الازدياد، السن (في `31/12/Y`)، العمر المعياري، الفارق العمري، وضعية السن الإلزامي (`≤ 16` / `> 16`)، تكرار المستوى الحالي، إجمالي التكرار المرصود ضمن السلك، درجة الخطر، سبب التصنيف.

---

### 4.4 طبقة الواجهة — `Pencil2.App`

#### `[MODIFY]` لوحة القيادة (`JourneyModels.cs`, `StudentDashboardQuery.cs`, `DashboardViewModel.cs`, `DashboardView.xaml`)
* توسيع `AgeBucket(int Age, int Males, int Females, int RiskCount = 0, int CriticalCount = 0)` وتوسيع `LevelBreakdown` بـ `CanonicalLevelKey`, `AverageAge`, `ExpectedAge`, `OverAgeRiskCount`, `OverAgeCriticalCount`, `AtRiskWithinCompulsoryAgeCount`, `MissingBirthDateCount`, `RiskRatePercent`.
* إزالة `DetermineLegalStatus` و`maxNormalAge = 16` الثابتة، واستبدالها بأوصاف دقيقة تفصل بين:
  * **الإلزامية القانونية:** `ضمن السن الإلزامي للتمدرس (≤ 16 سنة)` مقابل `فوق سن التمدرس الإلزامي (> 16 سنة)`.
  * **الملاءمة للمستوى:** `ضمن العمر المعياري` / `خطر (فارق ≥ +X)` / `حرج (فارق ≥ +Y)` أو تفصيل مختلط في عرض «جميع المستويات» (مثلاً: «15 سنة: 42 تلميذ — ضمن السن الإلزامي، منهم 5 خطر و2 حرج وفق مستوياتهم»).
* إضافة بطاقة `RiskCohort` تفاعلية: **«المتجاوزون للسن / الأكثر تكراراً»** تعرض العدد الإجمالي `(حرج + خطر)` وتوضح كم منهم ضمن السن الإلزامي (`≤ 16 سنة`)، وتنفذ `OpenAgeRiskStudentsCommand` عبر `INavigationService`.

#### `[MODIFY]` لائحة التلاميذ (`StudentListFilterStore.cs`, `StudentsListViewModel.cs`, `StudentsListView.xaml`) و `[NEW]` `AgeRiskListPdfDocument.cs`
* تطبيق **`INavigationTarget`** على `StudentsListViewModel` لاستقبال `StudentsListNavigationRequest(string? SchoolYear, string? CycleCode, string? CanonicalLevelKey, string? AgeRiskFilter)`.
* عند تفعيل الصفحة بوجود `NavigationParameter`: تطبيق المستوى المعياري وفلتر `AgeRisk` وتصفير `Query`/`Class`/`Gender` مؤقتاً دون الكتابة فوق `sl_filters` المحفوظ إلا عند تعديل يدوي لاحق، ثم مسح المعامل بعد استهلاكه.
* إضافة فلتر «خطر السن / التكرار» (الكل / خطر أو حرج / خطر فقط / حرج فقط / ضمن السن الإلزامي في حالة خطر) وعمود يعرض «السن (+الفارق) · شارة التكرار · شارة السن الإلزامي».
* تصدير Excel وPDF يتبع **الصفوف المفلترة المرئية (`_filtered`)** بنفس عقد `CaptureDocumentSnapshot()`، مع توثيق الفلاتر والسياسة المعتمدة في ترويسة الوثيقة.

#### `[MODIFY]` `StudentProfileViewModel.cs`, `[NEW]` `AgePolicySettingsViewModel.cs`, `[MODIFY]` `AppComposition.cs`
* تمرير `StudentProfileDto.AgeEvaluation` إلى `RiskInputs.AgeOverLevel` عند استدعاء `StudentRiskEngine.Compute`.
* واجهة إعدادات تخصيص الأعمار المعيارية والعتبات لكل سلك (بصلاحية `Capability.SchoolSettingsWrite` + زر «استعادة الافتراضي»).
* تسجيل الخدمات والمصدّرين في `AppComposition.cs`.

---

## 5. خطة التحقق والاختبار

### 5.1 الاختبارات الآلية
```powershell
dotnet test tests/Pencil2.Domain.Tests --filter "FullyQualifiedName~EducationLevelStageResolver|FullyQualifiedName~StudentAge|FullyQualifiedName~LevelAgePolicy"
dotnet test tests/Pencil2.Application.Tests --filter "FullyQualifiedName~RiskParityTests|FullyQualifiedName~StudentRiskEngine|FullyQualifiedName~StudentAgeRisk|FullyQualifiedName~LevelAgePolicy|FullyQualifiedName~StudentProfileQuery"
dotnet test tests/Pencil2.Application.Tests
dotnet test tests/Pencil2.Infrastructure.Tests --filter "FullyQualifiedName~EfStudentRepository|FullyQualifiedName~ClosedXmlAgeRisk"
dotnet test tests/Pencil2.App.Tests --filter "FullyQualifiedName~Dashboard|FullyQualifiedName~StudentsList|FullyQualifiedName~StudentProfile|FullyQualifiedName~AgePolicySettings"
```

### 5.2 حالات الاختبار الإلزامية
1. **موحّد المستويات:** تغطية رموز `QualifiantLevels` الـ 41، أسماء مسار العربية (`باكالوريا`/`بكالوريا`)، تمييز `1APIC` عن `1AP`، أولوية `ISectionLevelProvider`، وعدّ تغيير المسلك داخل نفس السنة تكراراً لنفس المستوى.
2. **قواعد التقييم والسن الإلزامي (16 سنة):**
   * تلميذ `15 سنة` في `1AC` → `WithinCompulsoryAge` + `Critical (+3)`.
   * تلميذ `17 سنة` في `2BAC` → `PastCompulsoryAge` + `Normal (0)` (لا يُصنَّف في حالة خطر).
   * تلميذ بدون `BirthDate` وبـ 2/3 تكرارات مرصودة → `CompulsoryStatus = Unknown` + `Risk`/`Critical`.
   * تاريخ ازدياد مستقبلي (`> Y-12-31`) → يُستبعد من `AverageAge` ويُحسب في `InvalidOrMissingBirthDateCount`.
   * استبعاد غير `Active` وحساب `RiskRatePercent` بمقام `EvaluatedCount`.
3. **تطابق المسارين (Profile vs Cohort Parity):** نفس التلميذ في سنة تاريخية مع تسجيل لاحق وتسجيل سابق `NotEnrolled` يعطي نفس `StudentAgeEvaluation` حرفياً في المسارين.
4. **حدود الحفظ وتغيّر السياسة:** رفض الحفظ بدون `SchoolSettingsWrite`، ورفض JSON غير صالح في `SettingsMinService.SetAsync`، وتحديث عناوين Excel/PDF ديناميكياً عند تغيير العتبات.
5. **اختبار قبول شامل (End-to-End):** تتبع نفس الفوج من `StudentDashboardQuery` ← التنقل عبر `INavigationTarget` إلى `StudentsListViewModel` (بوجود فلتر سابق محفوظ) ← التصدير عبر Excel وPDF والتأكد من تطابق الرموز والأعداد 100%.
6. **توافق محرك الخطر الذهبي:** نجاح جميع الحالات الـ 72 في `RiskParityTests`.

### 5.3 التحقق اليدوي
1. التحقق في **لوحة القيادة** (سنة حالية وسابقة) من متوسط السن الفعلي مقابل المعياري وتلميحات السن الإلزامي (`≤ 16 سنة`) مقابل تجاوز سن المستوى.
2. النقر على بطاقة **«المتجاوزون للسن / الأكثر تكراراً»** والتأكد من تطابق العدد في **لائحة التلاميذ** رغم وجود فلاتر قديمة محفوظة.
3. التحقق من ظهور معيار `تجاوز السن / التكرار` في الطبقة الأولى بملف التلميذ (بما في ذلك حالة التكرار دون تاريخ ازدياد).
4. تجربة تعديل العتبات في الإعدادات والتصدير (Excel / PDF) والتأكد من ديناميكية العناوين ثم استعادة الافتراضي.
