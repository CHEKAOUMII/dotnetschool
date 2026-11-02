# Spec: مطابقة مواد FET أولاً ثم الأساتذة حسب المادة

Status: implemented
Area: مركز الاستيراد ← استيراد جدول FET (`.fet`)
Owners in code:
`Pencil2.Application/ImportCenter/Fet/*`،
`Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs`،
`Pencil2.App/ImportCenter/Views/ImportCenterView.xaml`

---

## 1. المشكلة

عند استيراد ملف FET تبقى أسماء كثيرة دون مطابقة (19 أستاذاً في لقطة الشاشة)،
لأن أسماء الأساتذة والمواد في الملف مكتوبة بشكل يختلف عن التطبيق.

الوضع الحالي في الكود:

| الجزء | السلوك الحالي | أثره |
| --- | --- | --- |
| `FetTeacherResolver` | يطابق الأستاذ بالبطاقة الوطنية، ثم بالاسم البديل المحفوظ، ثم بالاسم الكامل بعد التنظيف. لا يوجد تطابق تقريبي. | أي اختلاف بسيط في كتابة الاسم يجعله «غير مطابق». |
| `FetTeacherMappingService.CandidateBuilder.AddSameSubject` | يقارن مادة FET بمادة الأستاذ عبر `SubjectAveraging.NormalizeSubjectName`. | «علوم 4» لا تساوي «علوم الحياة والأرض»، فتبقى مجموعة «نفس المادة» فارغة ويظهر كل الأساتذة. |
| `FetTimetableValidator.AddUnknownSubjectWarning` | يكتفي بتحذير عند رمز مادة رقمي غير معروف. | لا توجد مطابقة للمواد إطلاقاً. |
| جدول `subject_aliases` (`SubjectAlias`) | موجود في قاعدة البيانات وله `DbSet`، لكن لا يوجد مستودع أو خدمة تستعمله. | يمكن استعماله دون أي ترحيل (migration) جديد. |
| القائمة المنسدلة في `ImportCenterView.xaml` (السطور 608–624) | تعرض عناوين المجموعات «المادة: …» فقط، دون أسماء الأساتذة تحتها (حسب لقطة الشاشة). | المستخدم لا يستطيع الاختيار. يجب التحقق من هذا الخلل. |

## 2. الهدف

1. **الخطوة 1: مطابقة المواد.** كل اسم مادة في FET يُربط مرة واحدة بمادة رسمية
   من `SubjectCatalog` (رمز مثل `EARTH_SCIENCES`). يُحفظ الاختيار في
   `subject_aliases` لكل سلك، فلا يُعاد في الاستيراد القادم.
2. **الخطوة 2: مطابقة الأساتذة.** لكل أستاذ غير مطابق يظهر سطر فيه:
   - قائمة **المادة**، مملوءة مسبقاً من الخطوة 1.
   - قائمة **الأستاذ**، مصفّاة حسب المادة المختارة.
   - خيار «عرض كل الأساتذة» وبحث بالكتابة.
3. **لا مطابقة تلقائية بالتقريب.** الاقتراحات التقريبية ترتب القائمة وتملأ
   الاختيار الأولي فقط، والحفظ يتم بتأكيد المستخدم. هذا يحافظ على مبدأ
   `FetTeacherResolver`: الاقتراحات لا تصبح مطابقة تلقائية.

### خارج النطاق

- تعديل أسماء الأساتذة أو موادهم في سجل الأساتذة نفسه.
- إنشاء أستاذ جديد من شاشة المطابقة (يمكن إضافته لاحقاً).
- مطابقة الأقسام (`Classes`).

## 3. نموذج البيانات

### 3.1 هوية المادة

- **المادة الرسمية** = رمز من `SubjectCatalog.CodeToLabel`، ويُعرض باسمها
  العربي `SubjectCatalog.GetLabel(code)`.
- **مادة الأستاذ** تُحوَّل إلى رمز بـ
  `MassarSubjectAliases.ResolveCode(SpecialtySubject ?? Subject)`، وهي تقبل
  الأسماء الفرنسية مثل «EDUCATION PLASTIQUES».
  - إذا لم يتحول اسم المادة إلى رمز، يوضع الأستاذ في مجموعة
    «أساتذة بمادة غير مصنفة»، وتبقى ظاهرة دائماً في أسفل القائمة.

### 3.2 حفظ الأسماء البديلة للمواد

نستعمل `SubjectAlias` كما هو:

| الحقل | القيمة |
| --- | --- |
| `CycleCode` | السلك الحالي (`AccessPolicy.RequireCycle`) |
| `RawAlias` | اسم المادة كما ورد في FET |
| `NormalizedAlias` | `LookupNormalizer.Normalize(RawAlias)` |
| `SubjectCode` | الرمز الرسمي المختار |
| `Source` | `manual:fet` |
| `NormalizerVersion` | النسخة الحالية للمُنظِّف |

القيد الفريد الموجود `(cycle_code, normalized_alias)` يكفي: أسماء مواد FET
لا تتغير من سنة إلى أخرى داخل السلك نفسه، بخلاف الأساتذة (يُحفظون لكل سنة).

**مستودع جديد** في `Pencil2.Application/ImportCenter/Fet/ISubjectAliasStore.cs`:

```csharp
public interface ISubjectAliasStore
{
    Task<IReadOnlyList<SubjectAlias>> ListByCycleAsync(string cycleCode, CancellationToken ct = default);
    Task UpsertAsync(string cycleCode, string rawAlias, string subjectCode, string source, CancellationToken ct = default);
}
```

التنفيذ `EfSubjectAliasStore` في `Pencil2.Infrastructure/Repositories`، مع
تسجيله في `AppComposition`.

### 3.3 وثيقة الجدول المحفوظة (`timetable_data.data_json`)

نرفع `Version` من 2 إلى 3 ونضيف:

```jsonc
"subjectMetaBySource": {
  "علوم 4": {
    "sourceName": "علوم 4",
    "subjectCode": "EARTH_SCIENCES",      // null إذا لم تُطابق
    "matchStatus": "catalog|alias|manual|suggested|unmatched",
    "suggestedCode": "EARTH_SCIENCES",    // اقتراح فقط، لا يُعتمد
    "lessonCount": 42,
    "teacherKeys": ["tafwij:..."]
  }
},
"unresolvedSubjectSources": ["علوم 4", "رياضيات6"]
```

- كل حصة (`FetTimetableLesson`) تحتفظ بـ `Subject` الخام، وتضاف لها
  `SubjectCode` (قد تكون فارغة).
- **التوافق مع النسخ القديمة:** عند قراءة وثيقة بنسخة 2، يُحسب
  `subjectMetaBySource` عند الطلب من `subjects` ومن الحصص، ولا يُرفض الملف.
  `ValidateSavedDocument` يقبل غياب الحقلين الجديدين.

## 4. ترتيب مطابقة المادة (`FetSubjectResolver`)

دالة نقية (pure) في `Pencil2.Application/ImportCenter/Fet/FetSubjectResolver.cs`:

1. **رمز Massar الرقمي:** إذا كان `subject_raw` من 4 أرقام، نجرب
   `NotesCcSubjectResolver.ResolveK5` ← `catalog`.
   (يجب التحقق أن رموز FET هي نفسها رموز Massar. انظر §9.)
2. **اسم بديل محفوظ** في `subject_aliases` للسلك ← `alias`.
3. **اسم رسمي أو فرنسي معروف:** `MassarSubjectAliases.ResolveCode(raw)` ← `catalog`.
4. **بعد إزالة اللاحقة الرقمية:** نحذف الأرقام والمسافات في آخر الاسم
   («رياضيات6» ← «رياضيات»، «علوم 4» ← «علوم») ثم نعيد الخطوتين 2 و3 ←
   `catalog` فقط إذا كانت النتيجة رمزاً واحداً.
5. **اقتراح تقريبي** (§6) ← `suggested` مع `suggestedCode`، ويبقى
   `subjectCode = null`.
6. غير ذلك ← `unmatched`.

الحالات `catalog` و`alias` و`manual` تعتبر مطابقة. الحالتان `suggested`
و`unmatched` تتطلبان مراجعة.

## 5. ترتيب مرشحي الأستاذ بعد معرفة المادة

تعديل `FetTeacherMappingService.BuildCandidates`:

| المجموعة | المحتوى | الترتيب |
| --- | --- | --- |
| `automatic` | المرشحون من `FetTeacherResolver` (التباس الاسم أو البطاقة) | كما هو |
| `suggested` | أساتذة المادة نفسها مرتبين حسب التشابه مع الاسم الوارد (§6)، بدرجة ≥ 0.6 | الأعلى درجة أولاً |
| `same-subject` | باقي أساتذة المادة نفسها، أي المواد المطابقة لحصص هذا الأستاذ في FET | أبجدياً |
| `unclassified` | أساتذة بمادة غير مصنفة | أبجدياً |
| `other` | الباقون، ولا يظهرون إلا مع «عرض كل الأساتذة» | حسب المادة ثم الاسم |

- المقارنة بين المواد تتم **بالرمز** (`SubjectCode`) وليس بالاسم.
- `FetUnresolvedTeacher` يضاف له
  `IReadOnlyList<FetSubjectOption> SubjectOptions`، وهي المواد المطابقة لحصصه
  مرتبة حسب عدد الحصص، وأولها هو الاختيار الافتراضي.
- `FetTeacherCandidate` يضاف له `string? SubjectCode` و`double? Score`.
- **الاختيار الأولي:** إذا وُجد مرشح `suggested` واحد بدرجة ≥ 0.85 ويتقدم على
  الثاني بفارق ≥ 0.15، يُملأ في القائمة **دون حفظ**، ويظهر بجانبه وسم «مقترح».
- **الأسماء المؤقتة** مثل «رياضيات6» و«علوم 4» (اسم مادة + رقم): نستعمل
  الخطوة 4 من §4 على اسم الأستاذ لاستنتاج المادة. لا يوجد اقتراح بالاسم، وتظهر
  ملاحظة «اسم مؤقت في FET».

## 6. التطبيع العربي والتشابه (`ArabicNameSimilarity`)

نبدأ من `LookupNormalizer` و`TeacherNameKey` الموجودين، ونضيف لأغراض
الاقتراح فقط:

- توحيد الهمزات: أ إ آ ٱ ← ا، ؤ ← و، ئ ← ي.
- ة ← ه، ى ← ي.
- حذف التطويل (ـ) والتشكيل والأرقام والرموز.
- ضغط المسافات وإزالة «ال» في بداية كل كلمة عند المقارنة.
- الأرقام العربية والهندية ← لاتينية (`ImportNormalizer.ToLatinDigits`).

**الدرجة** = أكبر قيمة بين:
- تشابه Jaro-Winkler على النص المطبَّع كاملاً.
- تشابه المجموعات (token-set): يتجاهل ترتيب الاسم واللقب، مثل «دمسيري أحمد»
  و«أحمد دمسيري».

قاعدة ثابتة: الدرجة **لا تُستعمل أبداً** في `FetTeacherResolver.Resolve` ولا في
`FetSubjectResolver` كمطابقة نهائية.

## 7. الواجهة

### 7.1 شكل عام

قسم «مراجعة مطابقة جدول FET» يصبح خطوتين بمؤشر أعلى القسم:

```
[1 مطابقة المواد (3 متبقية)]  ──►  [2 مطابقة الأساتذة (19 متبقياً)]
```

- الخطوة 2 متاحة دائماً، لكن إذا بقيت مواد غير مطابقة يظهر تنبيه
  «طابق المواد أولاً للحصول على قائمة أساتذة أدق».
- يُفتح القسم تلقائياً على الخطوة 1 إذا بقيت مواد غير مطابقة، وإلا على الخطوة 2.

### 7.2 الخطوة 1: المواد

| الاسم في FET | الحصص / الأساتذة | الحالة | المادة في التطبيق |
| --- | --- | --- | --- |
| علوم 4 | 42 حصة · 3 أساتذة | مقترح | [علوم الحياة والأرض ▼] |
| رياضيات6 | 18 · 1 | غير مطابق | [اختر… ▼] |

- القائمة تعرض المواد الرسمية بمجموعتين: «مواد يدرّسها أساتذة المؤسسة» أولاً،
  ثم «باقي المواد».
- قابلة للبحث بالكتابة (`IsEditable` مع تصفية).
- المواد المطابقة تلقائياً تكون مطوية تحت «عرض المواد المطابقة (12)»، ويمكن
  تصحيحها.
- الزر «حفظ مطابقة المواد» يستدعي `FetSubjectMappingService.SaveAsync`، ثم يعيد
  تحميل الخطوة 2.

### 7.3 الخطوة 2: الأساتذة

| الأستاذ في FET (المواد · الأقسام) | الحالة | المادة | الأستاذ |
| --- | --- | --- | --- |
| أحمد دمسيري — رياضيات · 2APIC-7، 3APIC-4 | غير مطابق | [الرياضيات ▼] | [أحمد الدمسيري ★ مقترح ▼] |

- تغيير **المادة** يعيد تصفية قائمة **الأستاذ** فوراً من المرشحين الموجودين
  مسبقاً، دون طلب جديد للخدمة.
- خانة «عرض كل الأساتذة» لكل سطر.
- يُمنع اختيار الأستاذ نفسه لاسمين مختلفين في الحفظ نفسه، ويظهر تنبيه. القيد
  موجود أصلاً في `EnsureAliasAvailable`.
- الزر «حفظ المطابقات» يبقى كما هو (`FetTeacherMappingService.SaveAsync`).

### 7.4 إصلاح القائمة المنسدلة الحالية

قبل أي تعديل في الواجهة: التحقق لماذا تظهر عناوين المجموعات دون العناصر.
الاحتمالات:
- نمط `ComboBoxItem` في السمة (theme) يخفي العناصر داخل `GroupItem`.
- `VirtualizingPanel.IsVirtualizingWhenGrouping` مع ارتفاع محدود.
- `DisplayMemberPath` مع `ItemTemplate` موروث.

## 8. الخدمات والملفات

| ملف | جديد / تعديل | المسؤولية |
| --- | --- | --- |
| `Application/ImportCenter/Fet/ISubjectAliasStore.cs` | جديد | واجهة حفظ أسماء المواد البديلة |
| `Infrastructure/Repositories/EfSubjectAliasStore.cs` | جديد | تنفيذ EF على `SubjectAliases` |
| `Application/ImportCenter/Fet/FetSubjectResolver.cs` | جديد | §4 |
| `Application/ImportCenter/Fet/ArabicNameSimilarity.cs` | جديد | §6 |
| `Application/ImportCenter/Fet/FetSubjectMappingService.cs` | جديد | `GetUnresolvedAsync` و`GetAllAsync` و`SaveAsync` للمواد؛ يحدّث `subjectMetaBySource` و`SubjectCode` في الحصص، ويسجل في `IImportLifecycleAuditSink` |
| `Application/ImportCenter/Fet/FetTimetableCommitter.cs` | تعديل | يحسب `subjectMetaBySource` عند الاستيراد (نسخة 3) |
| `Application/ImportCenter/Fet/FetTimetableValidator.cs` | تعديل | تحذير جديد `FET_SUBJECT_UNMATCHED` (سطر لكل مادة) بدل الاكتفاء بالرمز الرقمي |
| `Application/ImportCenter/Fet/FetTeacherMappingService.cs` | تعديل | §5: المرشحون حسب الرمز، و`SubjectOptions`، و`Score` |
| `App/ImportCenter/ImportCenterViewModel.Fet.cs` | تعديل | حالة الخطوتين، و`FetSubjectMappingItem`، والتصفية حسب المادة |
| `App/ImportCenter/Views/ImportCenterView.xaml` | تعديل | §7 |
| `App/Resources/Strings.resx` و`Strings.fr.resx` | تعديل | نصوص جديدة بالعربية والفرنسية |
| `App/AppComposition.cs` | تعديل | تسجيل الخدمات الجديدة |

**الصلاحيات:**
- القراءة: `Capability.PageView("settings-imports")`.
- الكتابة: `Capability.ImportWrite`، مع احترام قاعدة السنة المغلقة
  (closed-year) المطبقة على باقي الاستيرادات.

## 9. أسئلة مفتوحة

1. هل `subject_raw` في ملفات FET لديك هو نفسه رمز مادة Massar ذو الأرقام
   الأربعة (مثل `0011`)؟ إذا كان كذلك، فالخطوة 1 من §4 تحل معظم المواد دون
   تدخل.
2. هل يكفي حفظ أسماء المواد البديلة **لكل سلك**، أم تريدها **لكل مؤسسة/سنة**؟
   (المقترح: لكل سلك.)
3. الأستاذ الذي يدرّس مادتين في FET، مثل الفيزياء والتكنولوجيا: هل نعرض المادة
   الأكثر حصصاً افتراضياً؟ (المقترح: نعم.)

## 10. معايير القبول

- استيراد الملف نفسه مرتين: في المرة الثانية لا تظهر مواد غير مطابقة، ولا
  أساتذة سبق ربطهم يدوياً.
- «علوم 4» ← «علوم الحياة والأرض» بعد اختيار يدوي واحد، وتظهر قائمة الأستاذ
  لأساتذة علوم الحياة والأرض فقط.
- اسم مكتوب بفرق همزة أو تاء مربوطة أو بترتيب مختلف يظهر أول القائمة بوسم
  «مقترح»، لكنه لا يُحفظ دون ضغط «حفظ المطابقات».
- وثيقة جدول قديمة (نسخة 2) تُفتح دون خطأ.
- كل الاختبارات الحالية في `Pencil2.Application.Tests/ImportCenter` تبقى ناجحة.

## 11. الاختبارات

- `FetSubjectResolverTests`: رمز رقمي، اسم بديل، اسم رسمي، اسم فرنسي، لاحقة
  رقمية، التباس، اقتراح فقط.
- `ArabicNameSimilarityTests`: الهمزات، ة/ه، ى/ي، ترتيب الكلمات، «ال»، أرقام
  هندية، أسماء فرنسية.
- `FetSubjectMappingServiceTests`: حفظ، تعارض اسم بديل، سنة مغلقة، صلاحيات،
  تحديث الوثيقة، تدقيق (audit).
- `FetTeacherMappingServiceTests`: المرشحون حسب الرمز، `SubjectOptions`، الاختيار
  الأولي، الأسماء المؤقتة، وثيقة نسخة 2.
- `FetTimetableCommitterTests`: نسخة 3، و`subjectMetaBySource`، و`SubjectCode` في
  الحصص.
- اختبار واجهة يدوي أو تلقائي (`.uitest`): الخطوة 1 ثم 2، وتغيير المادة يصفّي
  الأساتذة، و«عرض كل الأساتذة».

## 12. ترتيب التنفيذ

```mermaid
flowchart LR
  T01["01 إصلاح القائمة المنسدلة"] --> T07
  T02["02 مستودع أسماء المواد"] --> T04
  T03["03 FetSubjectResolver"] --> T04
  T03 --> T05
  T09["09 التشابه العربي"] --> T03
  T09 --> T06
  T04["04 خدمة مطابقة المواد"] --> T07
  T05["05 الاستيراد: نسخة 3"] --> T04
  T04 --> T06["06 مرشحو الأستاذ حسب المادة"]
  T06 --> T08
  T07["07 واجهة الخطوة 1"] --> T08["08 واجهة الخطوة 2"]
```

التذاكر في `issues/`.
