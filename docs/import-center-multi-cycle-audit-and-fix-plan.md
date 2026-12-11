# خطة تدقيق وإصلاح مركز الاستيراد (Import Center) — جميع المسارات والأسلاك التعليمية

- **تاريخ التدقيق:** 2026-12-07
- **النطاق:** جميع أنواع الاستيراد التسعة في صفحة مركز الاستيراد (`ImportKind`)، عبر السلكين التعليميين (الثانوي الإعدادي `secondary_collegial` والثانوي التأهيلي `secondary_qualifiant`)، والملفات المرتبطة في `Pencil2.Domain` و`Pencil2.Application` و`Pencil2.Infrastructure` و`Pencil2.App`.
- **المرجعية المعمارية:**
  - قاموس المصطلحات: [`GLOSSARY.md`](../GLOSSARY.md)
  - القرارات المعمارية: [`ADR-0001`](adr/0001-import-boundary-and-raw-row-provenance.md) و[`ADR-0002`](adr/0002-import-attempt-lifecycle-and-raw-retention.md)
  - الخطة التأسيسية السابقة (للمقارنة التاريخية): [`docs/dotnet-migration/import-center-improvement-plan.md`](dotnet-migration/import-center-improvement-plan.md)

---

## 1. الخلاصة التنفيذية: هل لكل سلك دواله أم دالة موحّدة؟

**جميع أنواع الاستيراد الثمانية المفعّلة تعمل عبر مسار واحد موحّد للسلكين معاً** (`ImportPipeline.PreviewAsync` ثم `ImportPipeline.CommitAsync`)، ويُمرَّر السلك التعليمي كمعامل عبر `ImportContext.CycleCode` المرتبط إلزامياً بسلك الجلسة النشطة في `ImportPipeline.BindContext` (`dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs`).

مع ذلك، كشف التدقيق الشامل لكل بطاقات الصفحة أن **معالجة السلك التعليمي والفحص القبلي (Preflight) وتناسق العقود بين القارئ والمدقّق والحافظ غير موحّدة** بين الأنواع، مما أنتج:
1. **أخطاء فعلية (Bugs)** في استيراد الأساتذة `PPR` والتحويلات `StudentArrivals`/`StudentDepartures` وجداول الحصص `FET`.
2. **تشتّت منطق تصنيف السلك التعليمي في 6+ مواضع مختلفة** بقواعد غير متطابقة.
3. **فجوات أمان وعزل** في استيراد الغياب ووضعية التلميذ والتحويلات وجداول الحصص.
4. **تكرار مكلف في التحليل والقراءة** (حتى 5 تمريرات كاملة في استيراد التلاميذ، و3 تمريرات في `FET` و`Grades`).
5. **عدم تناسق في تجربة الدفعات (`Batch`)** ووجود شيفرة معطّلة وملاحة معطوبة لبطاقة التوجيه (`Orientation`).

---

## 2. الجرد الكامل لجميع معادلات/مسارات مركز الاستيراد (9 أنواع)

| # | النوع (`ImportKind`) | القارئ (`Reader`) | المدقّق (`Validator`) | الحافظ (`Committer`) | نموذج التعامل مع السلك | الحالة وأبرز الفجوات |
|---|---|---|---|---|---|---|
| 1 | `MassarStudents` (لائحة التلاميذ) | `XlsxReader` / `XlsReader` / `CsvReader` | `StudentsValidator` | `StudentsCommitter` | موحّد بـ `CycleCode` + تصفية الملفات المختلطة | مفعّل — تكرار `Analyze` 5 مرات + تسرّب شرطه إلى `ImportPipeline` |
| 2 | `PprTeachers` (الأساتذة PPR) | `PprXmlReader` | `PprTeachersValidator` | `PprTeachersCommitter` | موحّد (الأساتذة على مستوى المؤسسة + انتماءات الأسلاك `CD_CYCLE`) | **خلل حرج (P0):** تعارض شرط الاسم الفرنسي يسبب تعطل الحفظ + عدم تطبيع `cycle_codes` في الحافظ + N+1 استعلامات + `IsNoOp` خاطئ |
| 3 | `FetTimetable` (جداول الحصص FET) | `FetReader` | `FetTimetableValidator` | `FetTimetableCommitter` | موحّد بـ `CycleCode` + تجاهل حصص السلك الآخر | مفعّل — يصنّف أول مجموعة فقط في الحصص المشتركة + يُدخل المجهول للسلك النشط + إعادة تحميل/مطابقة 3 مرات + `O(N²)` + شيفرة ميتة |
| 4 | `Grades` (النقط NotesCC) | `NotesCcReader` + `NotesCcIdentityProbe` | `GradesValidator` | `GradesCommitter` | موحّد بـ `CycleCode` (بادئة `O5`: `2A`/`3A`) + دفعات مجمّعة | مفعّل — `D9` يعتمد مصنّفاً أضعف + إعادة تحليل الرأس 3 مرات |
| 5 | `Absences` (الغياب Massar) | `MassarAbsenceReader` (`L1`/`L2`/`L3`/`L4`) | `AbsencesValidator` | `AbsencesCommitter` | موحّد بـ `CycleCode` | مفعّل — `school_code` في `L1` غير مفحوص + لا يولّد `DestinationSwitch` + الحافظ يعتمد الجلسة ضمنياً + تكرار تحليل الأرقام + دفعات بلا مجلد ولا تجميع بالسلك |
| 6 | `StudentStatus` (وضعية التلميذ) | `XlsxReader` / `XlsReader` / `CsvReader` | `StudentStatusValidator` | `StudentStatusCommitter` | موحّد بـ `CycleCode` | مفعّل — لا يميّز `FOREIGN_CYCLE` + لا يكشف تكرار الرمز بالملف + `ImportPreflight` يتجاوز الملفات المختلطة بصمت |
| 7 | `Orientation` (التوجيه) | — (غير مسجّل) | — (غير مسجّل) | — (غير مسجّل) | معطّل (`ORIENTATION_UNAVAILABLE`) | **رابط معطوب:** صفحة التوجيه تنقل المستخدم مباشرةً إلى بطاقة معطّلة |
| 8 | `StudentArrivals` (الوافدون) | `MassarStudentTransferReader` | `StudentTransferImport` | `StudentTransferImport` | موحّد بـ `CycleCode` | **خلل فعلي (P1):** يرفض المصنف متعدد الأوراق لمستويات نفس السلك + لا يفحص `ListCodeCyclesAsync` + تطبيع رمز غير موحّد |
| 9 | `StudentDepartures` (المغادرون) | `MassarStudentTransferReader` | `StudentTransferImport` | `StudentTransferImport` | موحّد بـ `CycleCode` | نفس فجوات `StudentArrivals` (يشتركان في نفس القارئ والمدقّق والحافظ) |

---

## 3. تفاصيل الخلل والفجوات المرصودة (مرتّبة بالأولوية)

### أولوية P0 — أخطاء تسبب فشلاً حقيقياً أو تسرّب بيانات بين الأسلاك

#### F01. تعطل حفظ أساتذة `PPR` عند توفر الاسم الفرنسي فقط (`full_name_fr`)
- **الموقع:**
  - `dotnet/src/Pencil2.Application/ImportCenter/Ppr/PprTeachersValidator.cs` (الأسطر 138–142)
  - `dotnet/src/Pencil2.Application/ImportCenter/Ppr/PprTeachersCommitter.cs` (الأسطر 100–111)
- **المشكلة:** `PprTeachersValidator` يقبل الصف إذا وُجد `full_name` **أو** `full_name_fr`، بينما `PprTeachersCommitter.ParseTeacherInput` يشترط `full_name` فقط ويرمي `InvalidOperationException` مما يؤدي لتراجع الصفقة بأكملها (`IMPORT_ROLLBACK`).
- **الإصلاح:** توحيد قاعدة الاسم في `PprTeachersCommitter` لاعتماد `NonEmpty(full_name) ?? NonEmpty(full_name_fr)` (بنفس سلوك `PprXmlReader.ReadFullName`) أو استخراج محلل مشترك `PprTeacherRowParser`.

#### F02. إسقاط انتماءات الأسلاك بصمت في `PprTeachersCommitter` عند ورود رموز غير مطبّعة
- **الموقع:**
  - `dotnet/src/Pencil2.Application/ImportCenter/Ppr/PprTeachersValidator.cs` (الأسطر 260–264، 520–526)
  - `dotnet/src/Pencil2.Application/ImportCenter/Ppr/PprTeachersCommitter.cs` (الأسطر 267، 359–363)
- **المشكلة:** المدقّق يطبّع `2A`/`3A`/`collegial`/`qualifiant`/`00`/`10` عبر `MapCycle`، بينما الحافظ يمرّر `cycle_codes` خاماً عبر `ParseCycles` دون تطبيع؛ فتُرفض الرموز غير المطبّعة بصمت عند `IsInstitutionCycleAsync`.
- **الإصلاح:** تمرير التطبيع عبر مصنّف الأسلاك الموحّد في كل من `PprXmlReader` و`PprTeachersValidator` و`PprTeachersCommitter`.

#### F03. رفض مصنفات التحويلات (`StudentArrivals`/`StudentDepartures`) متعددة الأوراق داخل نفس السلك
- **الموقع:** `dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/MassarStudentTransferReader.cs` (الأسطر 127–134)
- **المشكلة:** يجمع القارئ `level` ضمن `metadata` المشتركة على مستوى المصنف بالكامل؛ فإذا ضمّ المصنف ورقتين لمستويين مختلفين داخل **نفس السلك** (مثلاً الأولى إعدادي والثانية إعدادي)، يرمي `ImportTemplateException("يتضمن المصنف أوراق تحويلات بوجهات مختلفة.")`.
- **الإصلاح:** قصر فحص التطابق على مستوى المصنف على `schoolYear` و`school_name` والسلك التعليمي المستنتج، وإبقاء `level` على مستوى كل صف فقط.

---

### أولوية P1 — توحيد تصنيف السلك التعليمي وسدّ فجوات العزل والفحص القبلي

#### F04. تشتّت تصنيف وتطبيع وتسمية السلك التعليمي في 6+ مواضع
- **المواقع:**
  - `dotnet/src/Pencil2.Application/Levels/EducationCycles.cs`
  - `dotnet/src/Pencil2.Application/ImportCenter/MassarStudentCycleClassifier.cs`
  - `dotnet/src/Pencil2.Application/ImportCenter/MassarStudentRosterPolicy.cs` (الأسطر 44–54)
  - `dotnet/src/Pencil2.Application/ImportCenter/ImportPreflight.cs` (الأسطر 258–278، 850–911)
  - `dotnet/src/Pencil2.Application/ImportCenter/NotesCc/NotesCcCycleSemesterYear.cs` (الأسطر 19–58)
  - `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetCycleClassifier.cs` (الأسطر 10–77)
  - `dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/PprXmlReader.cs` (الأسطر 531–538)
  - `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.RosterPreview.cs` (الأسطر 34–54)
- **المشاكل الناتجة:**
  1. `ImportPreflight.DetectCycleFromLevelLabel` لا يتعرف على `"بكالوريا"` (بدون الألف الأولى) ولا `"collegial"`/`"qualifiant"`/`"tronc commun"`/`"2A"`/`"3A"`، وهذا يؤثر على الغياب والتحويلات ووضعية التلميذ والتحقق المتقاطع لـ `D9` في النقط واحتياطي `FET`.
  2. `ImportPreflight.DetectCyclesFromRows` يفحص `"level"` فقط دون `"section"`، ويتجاهل الفحص بصمت عندما يكون `detectedCycles.Count > 1` (ملفات مختلطة السلكين).
  3. `FetCycleClassifier.Classify` يرجع مبكراً عند مطابقة `yearName` دون كشف تعارضها مع `groupName`.
- **الإصلاح:** إنشاء مرجع واحد في طبقة `Application` (توسيع `EducationCycles` + `CycleCodes` أو إدخال `EducationCycleResolver`) يتولى:
  - تطبيع رمز السلك (`Canonicalize`: `2A`/`3A`/`00`/`10`/`collegial`/`qualifiant`/`primary` → الثوابت المعيارية).
  - استنتاج السلك من `(levelCode, levelLabel, sectionCode)` مع كشف صريح للتعارض (`Conflict`) ودعم لاحقة المجموعات `:G1`.
  - التسمية العربية الموحدة ومصدر واحد للترجمة.

#### F05. فجوات الفحص القبلي وعزل السلك في الغياب (`Absences`)
- **المواقع:**
  - `dotnet/src/Pencil2.Application/ImportCenter/ImportPreflight.cs` (الأسطر 228–282)
  - `dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesCommitter.cs` (الأسطر 81–148)
  - `dotnet/src/Pencil2.Application/Absences/AbsenceService.cs` (الأسطر 143–187)
- **المشاكل:**
  1. ملف `L1` يقرأ `school_code` من `C2` لكن `ImportPreflight` لا يفحصه للغياب (يفحصه فقط لـ `PPR` و`FET` و`Grades`).
  2. الغياب لا يعيد `DestinationSwitch` عند اختلاف السلك أو السنة في `ImportPreflight`.
  3. `AbsencesCommitter` يستدعي `AbsenceService.ListByYearAsync(context.SchoolYear)` و`ImportMonthlyAsync(context.SchoolYear, writes)` اللذين يقرآن السلك ضمنياً من `_actor.Current` بدل قبول `context.CycleCode` والتحقق منه صراحةً كما يفعل `AbsencesValidator` و`StudentsCommitter` و`GradesCommitter`.
- **الإصلاح:**
  - إضافة فحص `school_code` للغياب في `ImportPreflight` عندما يكون متوفراً في الميتاداتا (نموذج `L1`).
  - تفعيل `SuggestSwitch` في المسار العام للغياب والتحويلات ووضعية التلميذ عند اختلاف السلك/السنة حصراً.
  - إضافة تحقق صريح من تطابق `context.CycleCode` في `AbsencesCommitter` (أو تمرير `cycleCode` والتحقق من مطابقته لسلك الجلسة داخل `AbsenceService`).

#### F06. فجوات عزل السلك في جداول الحصص (`FET`)
- **المواقع:**
  - `dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/FetReader.cs` (الأسطر 462–493)
  - `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableRowRules.cs` (الأسطر 36–41)
  - `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableValidator.cs` (الأسطر 191–230)
- **المشاكل:**
  1. في الحصص المشتركة (`students_all` بأكثر من مجموعة)، `FetReader` يصنّف السلك من `slot.Students[0]` فقط ولا يفحص باقي المجموعات؛ فقد تتسرب حصة تجمع قسماً إعدادياً بآخر تأهيلي أو غير معروف دون تنبيه.
  2. `FetTimetableRowRules.IsInSessionCycle` يقبل أي قسم سلكه مجهول (`!CycleCodes.IsKnown(classCycle)`) داخل السلك النشط بتحذير فقط؛ في ملف `FET` مشترك للسلكين، أي تسمية غير مألوفة لقسم من السلك الآخر ستُحفظ داخل السلك الخاطئ.
- **الإصلاح:**
  - تصنيف جميع عناصر `slot.Students` في `FetReader`؛ إذا كانت كلها من سلك واحد يُعتمد، وإذا تعارضت يُوسَم الصف كمتعارض (`FET_CLASS_CYCLE_CONFLICT`) ويُرفض أو يتطلب تأكيداً صريحاً.
  - في الملفات التي ثبت احتواؤها على أكثر من سلك (`SkippedOtherCycle > 0`)، تحويل `FET_CLASS_CYCLE_UNKNOWN` من مجرد تحذير عابر إلى تنبيه يتطلب تأكيداً صريحاً (`IsExplicitReviewAcknowledgement`) قبل الحفظ.

#### F07. فجوات العزل والتحقق في `StudentStatus` و`StudentArrivals`/`StudentDepartures`
- **المواقع:**
  - `dotnet/src/Pencil2.Application/ImportCenter/StudentStatusValidator.cs` (الأسطر 68–113)
  - `dotnet/src/Pencil2.Application/ImportCenter/StudentTransferImport.cs` (الأسطر 14–84)
- **المشاكل:**
  1. `StudentStatusValidator` لا يستدعي `ListCodeCyclesAsync`؛ فيخلط بين التلميذ غير الموجود والتلميذ المسجّل في السلك الآخر (`FOREIGN_CYCLE`)، كما لا يكشف تكرار رمز التلميذ داخل الملف نفسه.
  2. `StudentTransferImport.Map` لا يستخدم `ImportNormalizer.NormalizeStudentCode` (لا يزيل المسافات أو الفاصلة العليا البادئة `'` أو `.0`) ويستعمل قاعدة طول/محارف مختلفة عن بقية المركز، كما لا يتحقق عبر `ListCodeCyclesAsync` من أن التلميذ غير مسجّل في السلك الآخر لنفس سنة البيانات.
  3. في `StudentTransferImport.CommitAsync` (السطران 44 و82)، يمرّر `cycle` القادم من الحارس إلى `store.SaveAsync` بينما يملأ الكيان بـ `context.CycleCode`؛ يجب توحيدهما.
- **الإصلاح:**
  - استخدام `ListCodeCyclesAsync` في `StudentStatusValidator` و`StudentTransferImport` لتمييز `FOREIGN_CYCLE` بدقة.
  - كشف تكرار رمز التلميذ في `StudentStatusValidator` (اعتماد آخر صف مع تحذير أو رفض صريح حسب السياسة).
  - توحيد تطبيع والتحقق من رمز مسار التلميذ في `StudentTransferImport` عبر `ImportNormalizer.NormalizeStudentCode` و`MassarStudentRosterPolicy.IsValidStudentCode`.

---

### أولوية P2 — الأداء، إزالة التكرار، العقود المرمّزة (ADR-0001)، وتكافؤ تجربة المستخدم

#### F08. القضاء على إعادة التحليل والقراءة المتكررة والانتقال التدريجي للعقود المرمّزة ([ADR-0001](adr/0001-import-boundary-and-raw-row-provenance.md))
- **المشاكل المرصودة:**
  - **`MassarStudents`:** استدعاء `MassarStudentRosterPolicy.Analyze` **5 مرات** في دورة معاينة + اعتماد واحدة (`ImportPreflight` ← `StudentsValidator` معاينة ← `StudentsValidator` اعتماد ← `ImportPipeline.CommitValidatedAsync:1137` ← `StudentsCommitter:26`)، مع تسرّب شرط `stage.Kind == ImportKind.MassarStudents` داخل `ImportPipeline`.
  - **`FetTimetable`:** إعادة تحميل الأساتذة والأسماء البديلة والمواد وإعادة تشغيل `FetTeacherResolver` و`FetSubjectResolver` 3 مرات (معاينة، إعادة تحقق عند الاعتماد، ثم داخل `FetTimetableCommitter.CreateDocumentJsonAsync`)، مع حلقة دمج `O(N²)` في `BuildActivities` (السطر 513: `activities.LastOrDefault(...)` + `IndexOf`).
  - **`PprTeachers`:**
    - استدعاء `_affiliationRepository.IsInstitutionCycleAsync` داخل حلقة كل أستاذ (N×M استعلامات) في `PprTeachersCommitter.GetInstitutionCyclesAsync` (الأسطر 289–302).
    - `CreateCommitResult` (السطر 312) يرجع `SaveState: FullySaved` حتى لو كان `Inserted + Updated == 0`، بدل `NoneSaved` + `IsNoOp = true`.
    - استغلال `GradeDiff` في `PprTeachersValidator.BuildReview` (السطر 350) لحمل إحصاءات الأساتذة بدل سجل ملخص مستقل.
  - **`Grades`:** إعادة استدعاء `NotesCcSubjectResolver.Resolve` و`NotesCcSemester.Resolve` في Preflight وValidator وCommitter.
  - **`Absences`:** تكرار `ParseAbsenceType` و`StoredKey` وتحليل الأرقام بين `AbsencesValidator.ParseEntry` و`AbsencesCommitter.TryParseEntry` (مع غياب فحص مضاعفات `0.5` والنطاق في الثاني).
  - **`StudentStatus`:** إعادة تحميل `ListCodeIndexAsync` وإعادة تطبيع الوضعيات في `StudentStatusCommitter`، وغياب `IsNoOp`.
- **الإصلاح:**
  - تخزين خطة/سياق موثّق ناتج عن إعادة التحقق داخل `CommitValidatedAsync` أو تمرير عقود مرمّزة (`Typed Payload`) كما يقرّر [ADR-0001](adr/0001-import-boundary-and-raw-row-provenance.md) (مع الحفاظ الكامل على إعادة التحقق الحديثة داخل معاملة الاعتماد وعلى `ImportStageToken` وبصمة SHA-256).
  - في `FetTimetableCommitter.BuildActivities`: استبدال البحث الخطي `O(N²)` بفهرس `Dictionary` لمفتاح النشاط المتصل لتحويله إلى `O(N)`.
  - في `PprTeachersCommitter`: تحميل أسلاك المؤسسة مرة واحدة في `LoadCommitStateAsync` وتصحيح `SaveState`/`IsNoOp`.
  - توحيد محلل أرقام الغياب (`AbsenceRowParser`) بين `AbsencesValidator` و`AbsencesCommitter`.

#### F09. توحيد تجربة الدفعات (`Batch`) بين النقط والغياب وتقليص تضخم `ImportCenterViewModel`
- **المواقع:**
  - `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs` (1173 سطراً)
  - `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.AbsencesBatch.cs` (592 سطراً)
  - `dotnet/src/Pencil2.App/ImportCenter/ImportBatchPlanner.cs`
- **المشكلة:** بطاقة النقط تدعم اختيار مجلد كامل وتجميع الملفات حسب `(السنة، السلك)` إلى مجموعة نشطة ومجموعات أخرى، بينما بطاقة الغياب تكرر منطق الإلغاء والتقدم والملخص دون دعم اختيار مجلد أو تجميع ملفات السلكين المختلطة (تُرفض ملفات السلك الآخر واحداً تلو الآخر).
- **الإصلاح:**
  - إضافة مسبر خفيف لهوية ملفات الغياب (`IMassarAbsenceIdentityProbe` على غرار `INotesCcIdentityProbe`) وتعميم التجميع حسب `(SchoolYear, CycleCode)` واختيار المجلد للغياب.
  - استخراج منسّق دفعات قابل للاختبار خارج `ImportCenterViewModel` لتقليل حجمه (يتجاوز حالياً 3,800 سطر عبر الملفات الجزئية).

#### F10. إصلاح مسار بطاقة التوجيه (`Orientation`)
- **المواقع:**
  - `dotnet/src/Pencil2.App/Orientation/OrientationViewModel.cs` (الأسطر 1036–1042)
  - `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs` (الأسطر 771–782)
- **المشكلة:** `OrientationViewModel.OpenImportCenterAsync` ينقل المستخدم إلى `"settings-imports"` مع `ImportKind.Orientation`، لكن البطاقة معطّلة دائماً (`IsEnabled = false`) ولا يوجد قارئ أو مدقّق أو حافظ مسجّل لها في `AppComposition.cs`.
- **الإصلاح (حسب الأولوية الوظيفية):**
  - **خيار قصير المدى:** تعطيل/إخفاء زر "الاستيراد من مركز الاستيراد" في `OrientationViewModel` مع توضيح الحالة حتى لا ينتهي المستخدم بصفحة معطّلة.
  - **خيار متوسط المدى:** بناء مسار `Orientation` الكامل (Reader + Validator + Committer) على نفس العقد الموحّد للسلكين وبنفس مصنّف السلك الموحّد.

---

### أولوية P3 — التنظيف وتقليل الديون التقنية

#### F11. إزالة الشيفرة المعطّلة في `ImportCenterViewModel` و`FetTimetableCommitter`
- **المواقع:**
  - `ImportCenterViewModel.cs` (`_switchDestinationCommand`، `SwitchDestinationAsync`، `IsSwitchButtonVisible => false`) و`ImportCenterViewModel.Batch.cs` (`_switchToGroupCommand`، `SwitchToGroupAsync`) — معطّلة جميعها بـ `() => false` بعد التحول إلى `HeaderGuidanceText` في `ImportCenterView.xaml`.
  - `FetTimetableCommitter.cs`: شيفرة قديمة غير مستخدمة بعد الانتقال إلى `TimetableDocumentCodec.BuildTimetablesProjection` (`JsonOptions` سطر 31، `BuildTimetables`/`BuildTeacherTimetable`/`BuildDaySchedule`/`AddLessonSlot` الأسطر 581–675، السجلات `FetTimetableDocument`/`DaySchedule`/`FetTimetableLesson` الأسطر 744–771).
- **الإصلاح:** حذف الشيفرة الميتة وتبسيط التبعيات (`_destinationSwitcher` و`_resumeSlot` إن ثبت عدم الحاجة لها، مع مراجعة اختبارات الـ ViewModel المرتبطة).

---

## 4. خطة التنفيذ المرحلية (Phased Roadmap)

كل مرحلة مستقلة وقابلة للدمج والاختبار بشكل منفصل دون كسر أي سلوك قائم أو تعارض مع `ADR-0001` / `ADR-0002`:

### المرحلة 1 — إصلاح الأعطال الحرجة وتوحيد مصنّف السلك (P0 + F04)
1. إصلاح `F01` و`F02` في `PprTeachersCommitter` + تحسين `IsInstitutionCycleAsync` (تخزين مؤقت مرة واحدة) + تصحيح `SaveState`/`IsNoOp`.
2. إصلاح `F03` في `MassarStudentTransferReader` (السماح بتعدد المستويات داخل نفس السلك في المصنف الواحد).
3. بناء مصنّف السلك الموحّد (`F04`) وربط `ImportPreflight` و`MassarStudentCycleClassifier` و`MassarStudentRosterPolicy` و`NotesCcCycle` و`FetCycleClassifier` و`PprXmlReader`/`PprTeachersValidator` و`ImportCenterViewModel.RosterPreview` به.
- **معيار التحقق:** اختبارات وحدة شاملة تغطي جميع صيغ الإعدادي والتأهيلي والابتدائي (`2A`/`3A`/`APIC`/`BAC`/`TC`/`بكالوريا`/`باكالوريا`/تعارض القسم والمستوى) + اختبارات انحدار لـ `PPR` و`Transfers`.

### المرحلة 2 — سدّ فجوات العزل والفحص القبلي عبر جميع الأنواع (P1: F05 + F06 + F07)
1. **`Absences` (`F05`):** تفعيل فحص `school_code` لملفات `L1`، وتوليد `DestinationSwitch`، والتحقق الصريح من `context.CycleCode` في `AbsencesCommitter`، وتوحيد `AbsenceRowParser`.
2. **`FET` (`F06`):** تصنيف جميع مجموعات `slot.Students` في `FetReader` وكشف تعارض الأسلاك في الحصص المشتركة، واشتراط تأكيد صريح لـ `FET_CLASS_CYCLE_UNKNOWN` في الملفات مختلطة السلك.
3. **`StudentStatus` و`StudentTransferImport` (`F07`):** إضافة `ListCodeCyclesAsync` لتمييز `FOREIGN_CYCLE`، وكشف التكرار في `StudentStatusValidator`، وتوحيد تطبيع رمز مسار التلميذ في `StudentTransferImport`.
- **معيار التحقق:** اختبارات عزل بين السلكين (إعدادي ↔ تأهيلي) لكل نوع من الأنواع الأربعة (الغياب، `FET`، وضعية التلميذ، التحويلات).

### المرحلة 3 — تحسين الأداء والعقود المرمّزة وتوحيد الدفعات (P2: F08 + F09 + F10)
1. إزالة تكرار `Analyze` الخماسي في `MassarStudents` وتسرّب شرطه في `ImportPipeline`، وإزالة إعادة التحميل والمطابقة المتكررة + تحسين `O(N²)` إلى `O(N)` في `FetTimetableCommitter`، واستبدال `GradeDiff` في `PprTeachersValidator` بملخص خاص.
2. استكمال العقود المرمّزة وفق [`ADR-0001`](adr/0001-import-boundary-and-raw-row-provenance.md) تدريجياً (بدءاً بـ `MassarStudents` و`Absences` ثم `Grades` و`FET`).
3. إضافة `IMassarAbsenceIdentityProbe` وتوحيد محرك الدفعات (`Batch`) وميزة اختيار المجلد وتجميع `(السنة، السلك)` بين النقط والغياب.
4. حسم مسار `Orientation` (`F10`): إما تعطيل رابط الملاحة مؤقتاً أو تنفيذ مسار استيراد التوجيه كاملاً.
- **معيار التحقق:** قياس زمن معاينة واعتماد ملفات كبيرة (2000 تلميذ / جدول FET كامل) قبل وبعد، واختبارات دفعات مختلطة السلك للغياب.

### المرحلة 4 — التنظيف وتخفيف الديون التقنية (P3: F11)
1. إزالة الدوال والسجلات الميتة في `FetTimetableCommitter.cs`.
2. حسم وإزالة أوامر `SwitchDestinationCommand`/`SwitchToGroupCommand` المعطّلة في `ImportCenterViewModel` (وتحديث الاختبارات المرتبطة بها).
3. تقسيم `ImportCenterViewModel` بتفويض منطق الدفعات إلى خدمة تنسيق مستقلة قابلة للاختبار بدون WPF.

---

## 5. أوامر التحقق المقترحة بعد كل مرحلة

```powershell
# اختبارات مركز الاستيراد في طبقة Application
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~Import"

# اختبارات القراء والتكامل في طبقة Infrastructure
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter "FullyQualifiedName~Import"

# اختبارات ViewModel والدفعات في طبقة App
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~ImportCenter"
```

---

## 6. قرارات مفتوحة تحتاج تأكيدك قبل التنفيذ

1. **بطاقة التوجيه (`Orientation`):** هل نكتفي مؤقتاً بإخفاء/تعطيل زر الانتقال من صفحة التوجيه، أم ندرج بناء مستورد التوجيه الكامل ضمن المرحلة 3؟
2. **أزرار تبديل السلك داخل مركز الاستيراد:** هل القرار نهائي بالاعتماد على الشريط العلوي فقط (`HeaderGuidanceText`) حتى نحذف شيفرة `SwitchDestination` المعطّلة نهائياً؟
3. **الحصص مجهولة السلك في `FET` (`FET_CLASS_CYCLE_UNKNOWN`):** هل تفضل منعها عند وجود ملف مختلط السلكين، أم قبولها بعد خانة تأكيد صريحة من المستخدم؟
