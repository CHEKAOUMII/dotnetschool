# خطة تنفيذ: نواة المعطيات المرجعية الوطنية

**المشروع:** dotnetschool (`dotnet/Pencil2.sln`)، تطبيق WPF ‏net10.0-windows، وEF Core 10 على SQLite/SQLCipher، واختبارات xUnit. البناء والاختبار عبر `dotnet/build.ps1`.
**تعتمد على:** `docs/school-reference-data-2025-26(1).md` و`docs/reference-data-implementation-plan.md`.
**علاقتها بالخطة الكاملة:** هذه نواة قابلة للتشغيل من مراحل R3أ وR3ب وR5أ وR5ب وR8. تؤجَّل R1 (المطبّع الموسَّع) وR2 (التدقيق) وR4 (أسماء مسار والاستيراد) وجدول التحويل القديم D13، والسريان بحسب الدورة D8.

## Problem Statement

لا يملك التطبيق كتالوجًا مرجعيًا قابلًا للتشغيل:
- `IStageRuleSetStore` مسجّل `AddUnavailable` في `dotnet/src/Pencil2.App/Services/AppComposition.cs:120`. لذلك صفحة `settings-defaults` (`StageRulesViewModel`) لا تحمّل شيئًا، والحفظ فيها تحقّق فقط ولا يكتب.
- لا توجد معاملات ولا نسب ولا أعداد فروض مزروعة.
- `LookupSeedData` يزرع الرموز الـ41 المفصّلة من `QualifiantLevels` مستويات (`TCSF` و`1BACSMF`...). أما المحلِّل فيبحث بمستوى `TC`/`1BAC`/`2BAC` (من `BranchDetection.InferQualifiantLevel`) ومسلك مثل `2BACSP` (من `BranchDetection.DetectBranch`). النتيجة أن أي معامل يُزرع بهذه المفاتيح يفشل على المفتاح الأجنبي إلى `education_levels`.

## Requirements (محسومة مع المستخدم)

1. **النطاق:** نواة قابلة للتشغيل: الكتالوجات، ومتجر القواعد، وصفحة الإدارة مع التصحيح المحلي وسجل التغييرات.
2. **المصدر:** كل المعطيات المرجعية وطنية تُزرع `official` لكل المؤسسات، وتشمل البنية والمعاملات والنسب وعدد الفروض. تصحيح المؤسسة طبقة `custom` محلية تغلب `official`. والتحديث الرسمي يصل مع إصدار جديد من التطبيق يرفع `seed_version`. كل قاعدة بيانات تخص مؤسسة واحدة، فلا `institution_id`.
3. **المرجع عند التعارض:** Bulletin 2025/26. المسالك التي لا Bulletin لها (`2BACSVT` و`2BACSMA`/`2BACSMB` والعلوم الزراعية وغيرها) تبقى بلا قاعدة وتظهر «قاعدة ناقصة» (`MISSING_RULE`). لا قيمة تخمينية ولا رجوع إلى 75/25 احتياطيًا.
4. **النسب:** §د.1 للتأهيلي و§د.2 للإعدادي من وثيقة المرجع. **عدد الفروض:** `StageRuleEditing.DefaultExamCounts` (للتأهيلي بمستوى `*`). التكنولوجيا في الإعدادي تبقى بلا نسبة.
5. **الخيار اللغوي والبرنامج:** لا يغيّران المعامل. المعامل واحد لكل الخيارات والبرامج في المستوى والمسلك نفسيهما. في الإعدادي تُزرع المعاملات بمسلك `*`.
6. **الصلاحيات:** الكتابة لمدير المؤسسة (`principal`) ولمشغّل التطبيق (`admin`).
7. **المواظبة والسلوك:** رمز جديد `CONDUCT`، معامل CC = 1 في التأهيلي، ونسبة رسمية 100/0.
8. **مصادر إضافية** (مذكرة 2026/27، وBulletins للمسالك الناقصة، وعدد الفروض للإعدادي): تُضاف لاحقًا برفع `seed_version`.

## Background (من الكود)

- **جداول القواعد في `0001_Baseline`** (`dotnet/src/Pencil2.Infrastructure/Migrations/20261011233444_0001_Baseline.cs`):
  - `subject_coefficients` و`exam_count_rules` و`subject_weight_rules` عليها قيد `source IN ('official','custom')`، ومعها `CHECK`: المعامل 1–20، وعدد الفروض 1–12، ومجموع النسبتين 10000.
  - مفاتيحها الفريدة (`LookupEntityConfigurations.cs` الأسطر 325 و353 و383) تتضمن `source`. فيتعايش صف `official` وصف `custom` للمفتاح نفسه، وهذا هو أساس مؤشر الانجراف.
- **`stage_rule_sets`:** مفتاحها الفريد `(school_year, revision)`، وحالاتها `draft`/`active`/`closed`، وفيها `reason NOT NULL`، ولا يوجد فيها `seed_version`.
- **`StageRuleResolver`** (`dotnet/src/Pencil2.Application/StageRules/StageRuleResolver.cs`):
  - المعامل يُحل في 4 خطوات: (مستوى، مسلك) ← (مستوى، `*`) ← (`*`، مسلك) ← (`*`، `*`).
  - عدد الفروض: المستوى ثم `*`. الوزن: مطابقة تامة على (سلك، مادة).
  - `Best()` يقدّم `custom`. ولا رجوع احتياطي، فالغياب يعطي `MISSING_RULE`.
- **`IStageRuleSetStore`** (`RuleSetPayload.cs`) فيه دالة واحدة: `GetActiveAsync(schoolYear, cycleCode)`. يستهلكه `StageRulesViewModel` و`GradesResultsViewModel`.
- **`LookupSeeder`:** يضيف الصفوف الناقصة، ويحدّث فقط إذا ارتفع `SeedVersion` (يساوي 1 حاليًا). لا يلمس صفوف `custom` ولا المحذوفة، ويتبنّى الصفوف ذات `source = NULL` رسمية.
- **`SubjectCatalog`** (`Domain/Grading/SubjectCatalog.cs`): فيه `SOCIAL_STUDIES` و`HISTORY_GEOGRAPHY` و`PHYSICAL_EDUCATION` و`PHYSICAL_EDUCATION_SPORT`، ولا يوجد فيه `CONDUCT`.
- **الصلاحيات:** `settings-defaults` محصورة في `admin` في `Application/Auth/PageAccess.cs:62` (مصفوفة فارغة، و`admin`/`developer` يتجاوزانها) وفي `App/Navigation/Navigation.cs:194`. المصفوفتان مكررتان.
- **غير موجود حاليًا:** جدول `rule_change_log`، ومجلد `reference-data/`، و`institution_id`.

## Proposed Solution

```mermaid
flowchart LR
  CSV[reference-data/*.csv<br/>موارد مضمّنة + provenance] --> RL[ReferenceDataLoader<br/>+ تحقق المجاميع]
  RL --> RP[RuleProvisioner<br/>EnsureYearAsync]
  LS[LookupSeeder<br/>6 مستويات + مسالك + CONDUCT] --> DB[(SQLite)]
  RP -->|official فقط، داخل معاملة + سجل| DB
  DB --> ST[EfStageRuleSetStore<br/>GetActiveAsync]
  ST --> RES[StageRuleResolver]
  UI[صفحة المعطيات المرجعية] --> SVC[ReferenceDataService<br/>custom / reset / labels]
  SVC -->|role admin/principal + reason| DB
  SVC --> LOG[rule_change_log]
```

### قرارات التصميم

- **مستودع البذور:** ملفات CSV مضمّنة (Embedded Resources) في `Pencil2.Infrastructure` تحت `reference-data/`:
  - الملفات: `levels.csv` و`streams.csv` و`coefficients.csv` و`weights.csv` و`exam-counts.csv`. مواد البذور تبقى من `SubjectCatalog` مع إضافة `CONDUCT`.
  - كل صف قاعدة يحمل عمود `provenance`، مثل `bulletin-2025-26:TCSF` أو `electron:subject-weights.js` أو `electron:exam-count-defaults.js`.
  - المطوّر يحدّث هذه الملفات ويرفع `seed_version` مع كل إصدار.
- **المستويات:**
  - الإعدادي: `1APIC` «الأولى إعدادي»، `2APIC` «الثانية إعدادي»، `3APIC` «الثالثة إعدادي». هذه هي الرموز التي يعيدها `CollegialLevels.MatchFromSection`.
  - التأهيلي: `TC` «الجذع المشترك»، `1BAC` «الأولى باكالوريا»، `2BAC` «الثانية باكالوريا».
  - صف `*` لكل سلك (`IsWildcard = true`).
  - الرموز الـ41 لا تُزرع مستويات بعد اليوم، وتنتقل إلى جدول التحويل المؤجَّل. يبقى صنف `QualifiantLevels` في الكود لاستعمالاته الأخرى.
- **المسالك التأهيلية** برموز `BranchDetection`: `TCS` و`TCLSH` و`1BACSM` و`1BACSE` و`1BACSEG` و`1BACSH` و`2BACSMA` و`2BACSMB` و`2BACSVT` و`2BACSP` و`2BACSH` و`2BACLET` و`2BACSEC` و`2BACSGC` و`2BACAO`، وفوقها `*` لكل سلك. أسماؤها العربية من وثيقة المرجع §أ.
- **المواد (D12):** «الاجتماعيات» ← `SOCIAL_STUDIES`، «التربية البدنية» ← `PHYSICAL_EDUCATION`، «المواظبة والسلوك» ← `CONDUCT` (جديد). ويبقى `HISTORY_GEOGRAPHY` و`PHYSICAL_EDUCATION_SPORT` في الكتالوج كما هما.
- **ربط Bulletin بالمفاتيح:**

| Bulletin | السلك | level_code | stream_code | مجموع CC |
|---|---|---|---|---:|
| `1APIC` | إعدادي | `1APIC` | `*` | 29 |
| `2APIC` | إعدادي | `2APIC` | `*` | 29 |
| `3APIC` | إعدادي | `3APIC` | `*` | 10 |
| `TCSF` | تأهيلي | `TC` | `TCS` | 31 |
| `TCLSH` | تأهيلي | `TC` | `TCLSH` | 28 |
| `1BACSMF` | تأهيلي | `1BAC` | `1BACSM` | 35 |
| `1BACSEF` | تأهيلي | `1BAC` | `1BACSE` | 37 |
| `1BACSH` | تأهيلي | `1BAC` | `1BACSH` | 26 |
| `2BACSPF` | تأهيلي | `2BAC` | `2BACSP` | 32 |
| `2BACSH` | تأهيلي | `2BAC` | `2BACSH` | 26 |
| `2BACL` (آداب) | تأهيلي | `2BAC` | `2BACLET` | 26 |

  القيم مأخوذة من جداول §2 و§3 في وثيقة المرجع، عمود CC وحده. لا يُحمَّل الجهوي ولا الوطني ولا الموحد.

- **النسب** (بالنقطة الأساسية، 10000 = 100%):
  - التأهيلي (§د.1):
    - `MATH` 10000/0
    - `FRENCH` 8000/2000
    - `ENGLISH` و`SPANISH` واللغات الألمانية والإيطالية و`FOREIGN_LANGUAGE_2` 6000/4000، والرموز تُؤخذ من `SubjectCatalog`
    - المواد المسمّاة صراحة في §د.1 بـ7500/2500: الفلسفة، الاجتماعيات، الفيزياء والكيمياء، العربية، علوم الحياة والأرض، التربية الإسلامية، التربية البدنية، المعلوميات، علوم المهندس، الاقتصاد والتدبير، الترجمة
    - `CONDUCT` 10000/0
    - أي مادة أخرى لا يُزرع لها صف
  - الإعدادي (§د.2):
    - `ENGLISH` و`ISLAMIC_EDUCATION` 6667/3333
    - `FRENCH` و`COMPUTER_SCIENCE` 8000/2000
    - `MATH` و`PHYSICAL_EDUCATION` 10000/0
    - `ARABIC` و`SOCIAL_STUDIES` و`EARTH_SCIENCES` و`PHYSICS_CHEMISTRY` 7500/2500
    - لا صف لـ`TECHNOLOGY`
- **عدد الفروض:** `DefaultExamCounts` محوَّلة من الأسماء العربية إلى رموز عبر `SubjectCatalog.ResolveCode`، بسلك التأهيلي ومستوى `*`. الإعدادي بلا صفوف.
- **مجموعة القواعد:** مجموعة `active` واحدة للسنة الدراسية النشطة، ينشئها `RuleProvisioner`. وتحمل `seed_version`، فإذا كان أقل من الحالي تُحدَّث صفوف `official` فيها فقط. صفوف `custom` لا تُلمس، والسنوات غير النشطة لا تُلمس. المؤجَّل: `cycle_profile_assignments` والسريان بحسب الدورة (D8). في هذه النواة يسري التصحيح على السنة النشطة كلها.
- **التصحيح المحلي:**
  - إضافة صف `custom` أو تعديله يتطلب سببًا إلزاميًا، ورقم مذكرة اختياريًا.
  - «العودة إلى الرسمي» تحذف صف `custom` حذفًا فعليًا، والقيمة القديمة تبقى في السجل.
  - تصحيح اسم مستوى أو مسلك أو مادة يجعل الصف `custom`. والعودة تعيد `source` إلى `NULL` وتطبّق البذرة فورًا.
  - كل كتابة تحدث في معاملة واحدة مع صف في `rule_change_log`.
- **`rule_change_log`:** يضم `id` و`changed_at` و`changed_by` و`table_name` و`rule_set_id` (قابل للفراغ) و`entity_key` (JSON) و`action` (`upsert_custom`/`reset_official`/`seed_update`/`label_update`/`label_reset`) و`old_value` و`new_value` و`reason` و`memo_ref`.

## Task Breakdown

### Task 0: كتابة الخطة في ملف ✔
- الهدف: إنشاء `docs/reference-data-core-plan.md` بمحتوى هذه الخطة.
- Demo: الملف موجود في `docs/`. بعده يُسأل المستخدم قبل بدء Task 1.

### Task 1: البنية الوطنية في البذور
- **الهدف:** زرع ستة مستويات مع `*`، والمسالك الحقيقية، وإضافة `CONDUCT`، وحذف الرموز الـ41 من بذور المستويات.
- **التوجيه:**
  - تعديل `dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupSeedData.cs` لتُقرأ المستويات والمسالك من `levels.csv` و`streams.csv` المضمّنين، أو من قوائم C# ثابتة إن كان ذلك أبسط في هذه المرحلة.
  - رفع `SeedVersion` إلى 2.
  - إضافة `CONDUCT` «المواظبة والسلوك» إلى بذور المواد، والتأكد أن `SubjectCatalog.ResolveCode("المواظبة والسلوك")` يعيد `CONDUCT`.
  - تحديث الاختبارات التي تفترض الرموز الـ41 (ابحث في `tests/` عن `QualifiantLevels` و`LookupSeedData`، ومنها `LookupPlumbingTests`).
- **الاختبارات:**
  - الزرع idempotent: التشغيل الثاني لا يدرج ولا يعدّل شيئًا.
  - ستة مستويات غير wildcard وثلاثة صفوف `*`.
  - كل مسلك تأهيلي يبدأ ببادئة مستوى موجود (`TC` و`1BAC` و`2BAC`).
  - صف `custom` لا يتغير عند رفع الإصدار.
- **Demo:** تشغيل التطبيق على قاعدة جديدة يُظهر ستة مستويات و15 مسلكًا تأهيليًا.

### Task 2: ملفات المعطيات المرجعية والمحمِّل
- **الهدف:** ملفات CSV مضمّنة للمعاملات والنسب وعدد الفروض، و`ReferenceDataLoader` يقرؤها إلى سجلات قوية النوع ويتحقق منها.
- **التوجيه:**
  - إنشاء `reference-data/coefficients.csv` بالأعمدة `cycle_code,level_code,stream_code,subject_code,coefficient,provenance`، من الجدول أعلاه ووثيقة المرجع §2 و§3، عمود CC فقط.
  - إنشاء `weights.csv` بالأعمدة `cycle_code,subject_code,exam_weight_bps,activity_weight_bps,provenance`.
  - إنشاء `exam-counts.csv` بالأعمدة `cycle_code,level_code,subject_code,exam_count,provenance`.
  - تسجيل الملفات `EmbeddedResource` في csproj.
  - المحمِّل يرمي خطأ واضحًا عند أي صف غير صالح.
- **الاختبارات:**
  - مجاميع CC لكل (مستوى، مسلك) كما في الجدول (29، 29، 10، 31، 28، 35، 37، 26، 32، 26، 26).
  - مجموع النسبتين 10000 لكل صف، وعدد الفروض بين 1 و12، والمعامل بين 1 و20.
  - كل رمز (سلك، مستوى، مسلك، مادة) موجود في بذور Task 1، ولا مفتاح مكرر.
  - `TECHNOLOGY` في الإعدادي بلا وزن، و`CONDUCT` في التأهيلي 10000/0.
  - التربية البدنية في `TCLSH` معاملها 2 (قيمة Bulletin)، ولا صفوف لـ`2BACSVT`.
- **Demo:** `dotnet test` يُظهر نجاح اختبارات المجاميع لكل Bulletin.

### Task 3: إضافات المخطط
- **الهدف:** إضافة عمود `seed_version INTEGER NULL` إلى `stage_rule_sets`، وإنشاء جدول `rule_change_log` وكيانه وإعداد EF له.
- **التوجيه:**
  - تحديث `StageRuleSet` (أو كيان EF المقابل) وتكوينه في `LookupEntityConfigurations.cs`.
  - إضافة `RuleChangeLog` إلى Domain وDbSet في `Pencil2DbContext.Modules.cs`.
  - إعادة توليد `0001_Baseline` وSnapshot (لا نشر بعد، فلا ترحيل جديد) مع الحفاظ على كل القيود الحالية.
  - تحقق من أن `Pencil2DesignTimeDbContextFactory` يعمل.
- **الاختبارات:** اختبار الانجراف (`ImportDriftTest`) ومصفوفة المفاتيح الأجنبية (`FkMatrixTests`) يشملان الجدول الجديد، و`PRAGMA foreign_key_check` فارغ.
- **Demo:** القاعدة الجديدة تحتوي الجدول والعمود، وكل الاختبارات الحالية خضراء.

### Task 4: `RuleProvisioner`، زرع القواعد الرسمية للسنة النشطة
- **الهدف:** `EnsureYearAsync(schoolYear)`:
  - إن لم توجد مجموعة `active` للسنة، تُنشأ بالمراجعة 1 و`reason = "بذور رسمية v{n}"` و`seed_version = n`، وتُزرع كل صفوف `official` من المحمِّل.
  - إن وُجدت و`seed_version` فيها أقل من الحالي: يُضاف الناقص، ويُعدَّل المختلف، ويُحذف صف `official` الذي خرج من البذور. يُسجَّل كل تغيير بـ`action = seed_update` و`changed_by = system`، ويُحدَّث `seed_version`.
  - كل ذلك في معاملة واحدة.
- **التوجيه:**
  - الصنف في `Pencil2.Infrastructure/Data/Lookups/` أو `StageRules/`.
  - يُستدعى من `StartupCoordinator` بعد `LookupSeeder` للسنة النشطة (من `ISchoolYearProvider`)، ومن حدث `ActiveYearChanged`.
  - إن لم توجد سنة نشطة يُتخطى بلا خطأ.
  - السنوات غير النشطة لا تُلمس.
- **الاختبارات:**
  - idempotent.
  - صفوف `custom` لا تُلمس عند رفع الإصدار.
  - رفع الإصدار يحدّث القيمة الرسمية ويضيف صف سجل.
  - مجموعة سنة سابقة لا تتغير.
  - فشل مُحاكى منتصف المعاملة لا يترك مجموعة نصف مزروعة.
- **Demo:** بعد الإقلاع تحتوي القاعدة مجموعة فعّالة للسنة النشطة فيها كل صفوف Bulletin والنسب وعدد الفروض.

### Task 5: `EfStageRuleSetStore` وتوصيله
- **الهدف:** تنفيذ `IStageRuleSetStore.GetActiveAsync(year, cycle)` من EF، وتسجيله في `AppComposition.cs` بدل `AddUnavailable<IStageRuleSetStore>`.
- **التوجيه:** تحويل الكيانات إلى `CoefficientRuleRow` و`ExamCountRuleRow` و`SubjectWeightRuleRow` و`StageRuleSet` (في `Domain/Grading/StageRuleEntities.cs`)، مع تصفية صفوف السلك والمحذوفة. يعيد `null` أو payload بلا مجموعة إذا لم توجد مجموعة فعّالة.
- **الاختبارات** (تكامل على SQLite مؤقت):
  - `ResolveCoefficient` للرياضيات في `TC`/`TCS` يعطي 4.
  - التربية البدنية في `TC`/`TCLSH` تعطي 2.
  - `2BAC`/`2BACSVT` يعطي `MISSING_RULE`.
  - الرياضيات في `1APIC` تعطي 5.
  - `ResolveWeights` للتكنولوجيا في الإعدادي يعطي `MISSING_RULE`، ولـ`CONDUCT` في التأهيلي يعطي 1.0/0.0.
  - صف `custom` يغلب `official`.
- **Demo:** صفحة `settings-defaults` الحالية تعرض المعاملات بدل رسالة «لا تتوفر نسخة قواعد».

### Task 6: `ReferenceDataService` للكتابة
- **الهدف:** منفذ في Application (`IReferenceDataService` أو port + service) وتنفيذ EF في Infrastructure، بالعمليات:
  - `UpsertCustomCoefficient` و`UpsertCustomExamCount` و`UpsertCustomWeight`
  - `ResetToOfficial` (لكل نوع)
  - `UpdateLabel` و`ResetLabel` (للمستويات والمسالك والمواد)
  - `GetChangeLogAsync`
  - قراءة للعرض: لكل مفتاح القيمة الرسمية والمحلية والفعّالة ومؤشر الانجراف، وقائمة القواعد الناقصة لكل (سلك، مستوى، مسلك).
- **التوجيه:**
  - التحقق بـ`StageRuleEditing.Validate`، مع إضافة تحقق وجود المستوى والمسلك والمادة في الكتالوجات.
  - السبب إلزامي (`REASON_REQUIRED`).
  - الدور يُفحص داخل الخدمة: `admin` أو `principal` (و`developer`) عبر `ICurrentUser`/`AppSession`، ويُرفض غيرهم برمز خطأ.
  - الكتابة والسجل في معاملة واحدة.
  - **الانجراف** يعني وجود صف `custom` وصف `official` للمفتاح نفسه، وقد تغيّر `official` بعد آخر تعديل `custom` (قارن `updated_at`، أو سجّل قيمة الرسمي وقت التصحيح في السجل).
- **الاختبارات:**
  - رفض دور `teacher`.
  - رفض عدد فروض 0 و13، ورفض نسبة مجموعها ≠ 10000، ورفض مادة أو مستوى غير موجود.
  - العودة إلى الرسمي تعيد القيمة الرسمية وتسجّل.
  - إضافة قاعدة `custom` لـ`2BACSVT` تجعل `ResolveCoefficient` ينجح.
  - تصحيح اسم مستوى يبقى بعد إعادة تشغيل `LookupSeeder`، و`ResetLabel` يعيد الاسم الرسمي.
- **Demo:** اختبار تكامل يصحّح معاملًا ثم يعيده، ويُظهر صفين في السجل.

### Task 7: الصلاحيات
- **الهدف:** فتح `settings-defaults` لـ`principal` إضافة إلى `admin`.
- **التوجيه:** تعديل `Application/Auth/PageAccess.cs` (السطر 62 تقريبًا) و`App/Navigation/Navigation.cs` (السطر 194 تقريبًا) معًا. يبقى `page_role_access` قادرًا على التخصيص.
- **الاختبارات:** `principal` يصل، و`teacher` و`viewer` لا يصلان، والمصفوفتان متطابقتان لهذه الصفحة.
- **Demo:** الدخول بحساب مدير يُظهر الصفحة في القائمة الجانبية.

### Task 8: صفحة «المعطيات المرجعية»
- **الهدف:** إعادة بناء `App/StageRules/StageRulesViewModel.cs` و`Views/StageRulesView.xaml` بعلامات تبويب: البنية (المستويات والمسالك والمواد مع تصحيح الأسماء)، والمعاملات، وعدد الفروض، والنسب، والقواعد الناقصة، والسجل.
- **التوجيه:**
  - قوائم السلك والمستوى والمسلك تأتي من القاعدة عبر خدمة القراءة، وتستبعد صفوف `*` من الاختيار. لا نصوص حرفية عربية للمستويات أو المواد في الواجهة.
  - كل صف يعرض: الرسمي، والمحلي، والفعّال، والمصدر، ومؤشر الانجراف.
  - نافذة تعديل فيها: القيمة، والسبب (إلزامي)، ورقم المذكرة (اختياري). وزر «العودة إلى الرسمي».
  - السنة والسلك من `ISchoolYearProvider` و`ICycleProvider`.
  - اتّبع نمط الـViewModel الحالي (`INotifyPropertyChanged` يدوي و`AsyncCommand`).
  - واجهة RTL، و`AutomationProperties.Name` للعناصر التفاعلية، وتنقّل كامل بلوحة المفاتيح.
- **الاختبارات** (ViewModel مع fakes):
  - التحميل والتصفية بحسب المستوى والمسلك.
  - التعديل والحفظ عبر الخدمة، وإلغاء التعديل.
  - رسالة خطأ عند غياب السبب.
  - ظهور مؤشر الانجراف.
  - ظهور التكنولوجيا في الإعدادي و`2BACSVT` في تبويب القواعد الناقصة.
  - تعطيل أزرار الكتابة لمستخدم بلا صلاحية.
- **Demo:** المدير يصحّح معامل التربية البدنية في مسلك ما، فيرى القيمة الفعّالة تتغير ويرى السجل، ثم يعيدها إلى الرسمي.

### Task 9: التحقق الشامل والتوصيل النهائي
- **الهدف:** تشغيل `dotnet/build.ps1` كاملًا (`-warnaserror` ثم الاختبارات)، وإصلاح أي فشل.
- **التوجيه:** اختبار سيناريو كامل في تكامل واحد:
  1. إقلاع على قاعدة جديدة
  2. `LookupSeeder` ثم `RuleProvisioner`
  3. حل معامل
  4. تصحيح محلي
  5. محاكاة رفع `seed_version` بقيمة رسمية جديدة للمفتاح نفسه
  6. بقاء التصحيح المحلي فعّالًا وظهور الانجراف
  7. العودة إلى الرسمي فتصبح القيمة الجديدة فعّالة
- يُحذف أي ملف مؤقت أُنشئ أثناء التحقق.
- **Demo:** البناء أخضر، والسيناريو يمر من البداية إلى النهاية.

## مؤجَّل صراحة (خارج هذه النواة)

- أسماء مسار (`massar_level_labels`)، و`language_options`/`programmes` على الأقسام، والاستيراد، وجدول التحويل `legacy-level-crosswalk.csv` (D13).
- السريان بحسب الدورة (D8: `effective_from_term`)، وتدفق `draft` ثم المراجعة ثم التفعيل، وإعادة ربط `cycle_profile_assignments`.
- تحرير الأسماء المستعارة، والتدقيق R2، وتحويل محرك الدرجات عن اشتقاق المسلك من نص القسم (R6).
- معاملات الجهوي والوطني والموحد.
- المسالك الناقصة (`2BACSVT` و`2BACSMA`/`2BACSMB` والعلوم الزراعية والإعدادي العام وغيرها)، ومذكرة 2026/27، وعدد الفروض للإعدادي: تُضاف لاحقًا برفع `seed_version`.

## مخاطر معروفة

- `2APIC` متحقَّق منه على مستوى المجموع فقط، ويُزرع رسميًا بقرار المستخدم.
- الاستيراد القديم قد يجلب الرموز الـ41 إلى `education_levels` بـ`source = NULL`، ويُعالج في مرحلة الاستيراد المؤجلة.
- المسالك بلا قواعد تعطي `MISSING_RULE` في صفحات النتائج حتى تُدخل محليًا أو تصل في إصدار لاحق. هذا مقصود، لأن الفشل المغلق أفضل من قيمة تخمينية.
