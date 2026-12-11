# Pencil2 — تقرير قياس بحث التلاميذ على SQLCipher/WAL

توثّق هذه الوثيقة نتائج القياس العملي القابل لإعادة التشغيل لبحث التلاميذ وفق البند 6 من [خطة التنفيذ الموحّدة](pencil2-unified-implementation-plan.md) و[معايير قاعدة البيانات في المشروع](../audits/pencil2-database-standards.md)، من دون أي تعديل على سلوك المطابقة أو ملفات الإنتاج أو بيانات المستخدم الفعلية.

## إعادة القياس بعد إصلاح البحث في الأسماء القديمة

استخدم اختبار القبول البيانات نفسها بعد إضافة تطبيع الاسم عند القراءة للسجلات التي ينقصها مفتاح البحث. أعاد المساران التلاميذ الخمسة عند البحث عن «أحمد قديم»، وأعاد البحث بوسط الرمز السجلات الخمسة عشر نفسها بالترتيب المتوقع لكل مسار. ظلّ ترتيب اللائحة العربية صحيحًا عبر ٣٠٠٠ صف.

| العملية | وسيط الزمن بعد الإصلاح |
| --- | ---: |
| تحميل لائحة السلك | ٣٠٫٤ ملّي ثانية |
| البحث بوسط الرمز في اللائحة المحمّلة | ٠٫٢١ ملّي ثانية |
| البحث المباشر بوسط الرمز | ١٫٩٨ ملّي ثانية |
| الاستعلام الكامل بوسط الرمز أثناء كتابة متواصلة | ١٫٤٣ ثانية |

تضمّن التشغيل ٩٣ كتابة متزامنة واكتمل من دون أخطاء قراءة أو كتابة. قورنت به تجربة فحص وضع WAL قبل ضبطه. تغيّرت الأزمنة الوسطية، لكنّ زمن P95 للاستعلام الكامل بلغ نحو ٢٫٩٩ ثانية أثناء تشغيل اختبارات أخرى. لم يُعتمد هذا التغيير في الإنتاج. القياس يثبت التباطؤ تحت الضغط، ولا يعزل سببه.

الأقسام الآتية توثّق **خط الأساس قبل إصلاح البحث بالأسماء القديمة**.
## 1. البيئة وإعداد قاعدة البيانات الاصطناعية

| البند | القيمة الفعلية المقاسة |
| --- | --- |
| وقت القياس (UTC) | `2026-12-06 15:51:47Z` |
| نظام التشغيل والعتاد | `Microsoft Windows 11 Pro` (`10.0.26300`, `X64`) · `AMD Ryzen 7 5800H` (`8` نوى / `16` خيطًا منطقيًا) |
| بيئة التشغيل وإعداد البناء | `.NET 10.0.15` (`SDK 10.0.404`) · بناء `Release` |
| SQLite / SQLCipher | SQLite `3.39.2` · SQLCipher `4.5.2 community` |
| إعدادات الاتصال (PRAGMA) | `journal_mode=wal`, `foreign_keys=1`, `synchronous=1 (NORMAL)`, `temp_store=2 (MEMORY)`, `busy_timeout=5000` |
| حجم الملف المشفّر | `6.79 MiB` (`7,122,944` بايت) بعد `wal_checkpoint(TRUNCATE)`، وحجم WAL الابتدائي `0.0 KiB` |
| نطاق السلك المختار (`secondary_collegial` · `2026/2027`) | `3,000` سجل تلميذ حي موزّع على `90` قسمًا (`1AC-1..30`, `2AC-1..30`, `3AC-1..30`)؛ تتضمّن `60` صفًا قديمًا بلا `normalized_full_name` وبلا `students.level`، و`20` صفًا بلا `birth_date`، و`120` بوضعيات غير نشطة، و`15` برمز يتوسّطه `"4567"`، و`10` بتاريخ ميلاد `2012-05-14` |
| إجمالي صفوف جدول `students` | `7,050` صفًا (`3,000` هدف + `150` محذوف منطقيًا في السلك/السنة نفسها + `1,500` في سنة بيانات سابقة `2025/2026` + `1,200` في سلك `primary` + `1,200` في سلك `secondary_qualifiant`) |
| بيانات خلفية إضافية | `3,000` سجل نقطة في `grades` + `1,500` سجل في `absences` + `165` قسمًا في `sections` |
| منهجية التوقيت | `5` دورات إحماء + `25` دورة قياس لكل عملية (`Stopwatch.GetTimestamp`) على ملف مؤقت معزول |

### أمر إعادة التشغيل

```powershell
dotnet test -c Release dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj `
  --filter "FullyQualifiedName~StudentSearchMeasurementAcceptanceTests" --verbosity normal
```

*(لتصدير جدول الخام تلقائيًا إلى ملف محدد يمكن ضبط متغيّر البيئة `PENCIL2_WRITE_SEARCH_MEASUREMENT_PATH` قبل التشغيل.)*

## 2. مسار `StudentListQuery` (أزمنة وسطيّة مفصولة: قاعدة البيانات مقابل الذاكرة مقابل الاستعلام الكامل)

| المسار / العملية | عدد الصفوف | الوسيط (ms) | P95 (ms) | الأدنى (ms) | الأعلى (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| **قراءة القاعدة فقط:** `EfStudentRepository.ListByYearAsync` | 3,000 | **38.078** | 53.753 | 32.846 | 56.862 |
| **قراءة القاعدة فقط:** `SectionLevelProvider.GetLevelsAsync` | 90 | **1.113** | 1.839 | 0.890 | 2.196 |
| **تحميل الصفحة الأولي:** `StudentListQueryService.LoadListAsync` (قاعدة البيانات + DTO + الخيارات) | 3,000 | **45.072** | 53.209 | 37.395 | 54.109 |
| **في الذاكرة:** `Apply("أحمد") + Sort(full_name, ar) + Page(1, 20)` | 105 | **1.369** | 1.645 | 1.002 | 1.791 |
| **في الذاكرة:** `Apply("الإدريسي" اسم عائلي) + Sort(full_name, ar) + Page(1, 20)` | 150 | **1.029** | 1.364 | 0.744 | 2.257 |
| **في الذاكرة:** `Apply("4567" وسط الرمز) + Sort(massar_code) + Page(1, 20)` | 15 | **0.395** | 0.542 | 0.330 | 0.848 |
| **في الذاكرة:** `Apply("14/05/2012" بديل تاريخ الميلاد) + Sort(full_name, ar)` | 10 | **4.244** | 4.671 | 3.086 | 5.209 |
| **في الذاكرة:** تصفية مركّبة (`level=2AC`, `section=2AC-5`, `gender=F`, `text="فاطمة"`) | 0 | **0.121** | 0.129 | 0.083 | 0.166 |
| **في الذاكرة:** فرز كل `3,000` صف بالاسم العربي `Sort(full_name, ar, asc)` | 3,000 | **5.741** | 6.302 | 4.329 | 6.892 |
| **في الذاكرة:** فرز كل `3,000` صف بتاريخ الميلاد `Sort(birth_date, ar, asc)` | 3,000 | **3.619** | 3.954 | 2.359 | 4.857 |
| **كامل (`QueryAsync` مع إعادة القراءة):** كل اللائحة مرتّبة بالاسم (صفحة 1/20) | 3,000 | **40.903** | 47.238 | 34.924 | 48.173 |
| **كامل (`QueryAsync` مع إعادة القراءة):** وسط الرمز `"4567"` | 15 | **34.527** | 38.779 | 28.326 | 43.918 |
| **كامل (`QueryAsync` مع إعادة القراءة):** الاسم `"أحمد"` | 105 | **35.271** | 48.618 | 31.095 | 55.601 |
| **كامل (`QueryAsync` مع إعادة القراءة):** بديل تاريخ الميلاد `"14/05/2012"` | 10 | **41.776** | 54.883 | 33.973 | 55.568 |

## 3. مسار `EfStudentRepository` (الاستعلام المباشر في SQLCipher)

| المسار / العملية | عدد الصفوف | الوسيط (ms) | P95 (ms) | الأدنى (ms) | الأعلى (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| `EfStudentRepository.ListPagedAsync` (صفحة 1، 20 صفًا + `COUNT(*)`) | 20 | **3.025** | 4.294 | 2.145 | 6.614 |
| `EfStudentRepository.SearchAsync(name: "أحمد")` | 98 | **4.517** | 6.436 | 3.104 | 7.133 |
| `EfStudentRepository.SearchAsync(name: "أحمد", className: "1AC-1")` | 34 | **1.388** | 1.718 | 1.021 | 1.976 |
| `EfStudentRepository.SearchAsync(code: "4567")` (وسط الرمز `%4567%`) | 15 | **3.530** | 4.493 | 2.817 | 6.321 |
| `EfStudentRepository.SearchAsync(className: "1AC-1")` | 34 | **1.218** | 1.631 | 0.959 | 1.954 |
| `EfStudentRepository.GetByCodeAsync("G134567005")` | 1 | **0.781** | 1.276 | 0.519 | 2.065 |
| `EfStudentRepository.GetByStatusAsync(searchTerm: "4567")` | 0 | **7.361** | 8.747 | 5.975 | 9.368 |

## 4. القراءة أثناء كتابة متزامنة على SQLCipher/WAL

شُغّل كاتب خلفي على اتصال منفصل ينفّذ معاملات تحديث حقيقية على جدول `students` (مع كتابة `audit_log` المصاحبة عبر `AuditSaveChangesInterceptor`) طوال نافذة القياس المتزامن:

- عدد الكتابات الملتزمة المتزامنة أثناء نافذة القياس: **`90`**
- أخطاء القراءة / الكتابة (`SQLITE_BUSY` أو غيرها): **`0` / `0`**
- ثبات عدد الصفوف والنتائج عبر جميع التكرارات: **متسق 100%**

| المسار / العملية أثناء الكتابة المتزامنة | عدد الصفوف | الوسيط (ms) | P95 (ms) | الأدنى (ms) | الأعلى (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| `StudentListQueryService.LoadListAsync` | 3,000 | **34.641** | 2,373.562 | 26.292 | 2,495.497 |
| `StudentListQueryService.QueryAsync("4567")` | 15 | **1,496.856** | 1,570.216 | 1,284.912 | 1,694.457 |
| `EfStudentRepository.SearchAsync(name: "أحمد")` | 98 | **4.862** | 921.152 | 4.282 | 944.681 |
| `EfStudentRepository.SearchAsync(code: "4567")` | 15 | **4.606** | 1,003.817 | 3.475 | 1,083.280 |

> **ملاحظة تشخيصية مهمّة عن ذيل الزمن (P95) أثناء الكتابة المستمرة:**
> لا يزال الوسيط للاستعلامات المباشرة (`4.61–4.86 ms`) ولتحميل اللائحة (`34.64 ms`) قريبًا جدًا من الحالة الهادئة وبلا أي خطأ قفل، لكن ذيل الزمن (`P95 ≈ 921–2,374 ms`، ووسيط `QueryAsync` التي تفتح اتصالي `DbContext` متعاقبين لكل نداء) يظهر بوضوح تحت ضغط ~18 معاملة كتابة/ثانية. يُنفّذ الاتصال إعدادات SQLCipher وWAL عند الفتح. لم يعزل هذا القياس زمن كل إعداد أثناء التنافس.

## 5. التحقق من المطابقة والترتيب العربي والصفوف القديمة وتاريخ الميلاد

| محور التحقق | النتيجة الفعلية المثبتة بالاختبار |
| --- | --- |
| **البحث من وسط الرمز (`"4567"`)** | أعاد `StudentListQuery` و`EfStudentRepository.SearchAsync(code: "4567")` **15 نتيجة متطابقة 100%** ومحصورة في `secondary_collegial` و`2026/2027` والصفوف الحية فقط (مع استبعاد الصفوف المشابهة في `primary` و`secondary_qualifiant` و`2025/2026` والمحذوفة منطقيًا). |
| **الترتيب العربي (`CultureInfo("ar")`, `CompareOptions.IgnoreCase`)** | حتمي ومستقر 100% عبر جميع `3,000` صف (بما في ذلك أشكال الهمزة `أ/إ/آ` والأسماء المركّبة)، ويستغرق في الذاكرة **5.74 ms** وسطيًا. |
| **مقارنة `"أحمد"` بين المسارين** | أعاد `StudentListQuery` **105** نتائج، مقابل **98** نتيجة من `EfStudentRepository.SearchAsync(name: "أحمد")`. يعود الفارق إلى الصفوف القديمة التي تفتقر إلى `normalized_full_name` (5 صفوف `"أحمد قديم"`) وإلى صفوف `family_name`/الوسط التي لا يغطّيها البحث ببداية `normalized_full_name` وحده. |
| **الصفوف القديمة بلا `normalized_full_name`** | الصفوف القديمة الـ60 (ومنها 5 باسم `"أحمد قديم"` ووسط رمز `"7766"` وبحقل `students.level` فارغ): يجدها `StudentListQuery` **5/5** ويشتقّ مستواها الصحيح من جدول `sections`؛ ويجدها `EfStudentRepository.SearchAsync(code: "7766")` **5/5**؛ بينما يعيد `EfStudentRepository.SearchAsync(name: "أحمد قديم")` **0/5** لأن `normalized_full_name IS NULL` لا يطابق `LIKE`. |
| **بديل تاريخ الميلاد (`"14/05/2012"`)** | طابق `StudentListQuery` بدقة **10/10** عبر مقارنة التاريخ المعيارية ضد `2012-05-14` عند غياب مطابقة بالاسم أو الرمز. |
| **حالة فرز تاريخ الميلاد (`birth_date`)** | على الصفوف المقروءة من القاعدة (`DateOnly?` → `yyyy-MM-dd` أو سلسلة فارغة): الفرز زمني صحيح تمامًا، وتأتي الصفوف الفارغة الـ`20` أولًا في التصاعدي وآخرًا في التنازلي. أما عند وجود سلاسل تاريخ غير ISO مختلطة في `StudentDto` (مثل `"15/03/2012"` مع `"2011-09-01"`), فإن `StudentListFiltering.Sort` يرتّبها معجميًا كنص عبر `ArabicCulture.CompareInfo` (`""` ثم `"15/03/2012"` ثم `"2011-09-01"`). |

## 6. خطط الاستعلام (`EXPLAIN QUERY PLAN`)

### 6.1 `EfStudentRepository.ListByYearAsync` (قراءة اللائحة لـ `StudentListQuery`)

```sql
SELECT "s"."id", "s"."archived_at", "s"."birth_date", "s"."birth_place", "s"."code", "s"."created_at", "s"."cycle_code", "s"."deleted_at", "s"."family_name", "s"."full_name", "s"."gender", "s"."level", "s"."normalized_full_name", "s"."normalizer_version", "s"."registration_type", "s"."school_name", "s"."school_year", "s"."section", "s"."status", "s"."updated_at"
FROM "students" AS "s"
WHERE "s"."deleted_at" IS NULL AND "s"."school_year" = @schoolYear AND "s"."cycle_code" = @cycleCode AND "s"."archived_at" IS NULL
ORDER BY "s"."section", "s"."full_name"
```

```text
[4/0] SEARCH s USING INDEX IX_students_school_year_cycle_code_section (school_year=? AND cycle_code=?)
[47/0] USE TEMP B-TREE FOR RIGHT PART OF ORDER BY
```

### 6.2 `SectionLevelProvider.GetLevelsAsync` (اشتقاق المستويات من الأقسام)

```sql
SELECT "s"."section_code", "s"."level_code"
FROM "sections" AS "s"
WHERE "s"."deleted_at" IS NULL AND "s"."school_year" = @schoolYear AND "s"."cycle_code" = @cycleCode
```

```text
[3/0] SEARCH s USING INDEX IX_sections_school_year_cycle_code (school_year=? AND cycle_code=?)
```

### 6.3 `EfStudentRepository.ListPagedAsync` (صفحة 1، 20 صفًا)

**الاستعلام #1 (`COUNT`):**
```sql
SELECT COUNT(*)
FROM "students" AS "s"
WHERE "s"."deleted_at" IS NULL AND "s"."school_year" = @schoolYear AND "s"."cycle_code" = @cycleCode AND "s"."archived_at" IS NULL
```
```text
[4/0] SEARCH s USING INDEX IX_students_school_year_cycle_code_status (school_year=? AND cycle_code=?)
```

**الاستعلام #2 (الصفحة):**
```sql
SELECT "s"."id", "s"."archived_at", "s"."birth_date", "s"."birth_place", "s"."code", "s"."created_at", "s"."cycle_code", "s"."deleted_at", "s"."family_name", "s"."full_name", "s"."gender", "s"."level", "s"."normalized_full_name", "s"."normalizer_version", "s"."registration_type", "s"."school_name", "s"."school_year", "s"."section", "s"."status", "s"."updated_at"
FROM "students" AS "s"
WHERE "s"."deleted_at" IS NULL AND "s"."school_year" = @schoolYear AND "s"."cycle_code" = @cycleCode AND "s"."archived_at" IS NULL
ORDER BY "s"."section", "s"."full_name"
LIMIT @p3 OFFSET @p
```
```text
[10/0] SEARCH s USING INDEX IX_students_school_year_cycle_code_section (school_year=? AND cycle_code=?)
[59/0] USE TEMP B-TREE FOR RIGHT PART OF ORDER BY
```

### 6.4 `EfStudentRepository.SearchAsync(name: "أحمد")`

```sql
SELECT "s"."id", "s"."archived_at", "s"."birth_date", "s"."birth_place", "s"."code", "s"."created_at", "s"."cycle_code", "s"."deleted_at", "s"."family_name", "s"."full_name", "s"."gender", "s"."level", "s"."normalized_full_name", "s"."normalizer_version", "s"."registration_type", "s"."school_name", "s"."school_year", "s"."section", "s"."status", "s"."updated_at"
FROM "students" AS "s"
WHERE "s"."deleted_at" IS NULL AND "s"."school_year" = @schoolYear AND "s"."cycle_code" = @cycleCode AND "s"."archived_at" IS NULL AND "s"."normalized_full_name" LIKE @pattern ESCAPE '\'
ORDER BY "s"."section", "s"."full_name"
```

```text
[5/0] SEARCH s USING INDEX IX_students_school_year_cycle_code_section (school_year=? AND cycle_code=?)
[51/0] USE TEMP B-TREE FOR RIGHT PART OF ORDER BY
```

### 6.5 `EfStudentRepository.SearchAsync(name: "أحمد", className: "1AC-1")`

```sql
SELECT "s"."id", "s"."archived_at", "s"."birth_date", "s"."birth_place", "s"."code", "s"."created_at", "s"."cycle_code", "s"."deleted_at", "s"."family_name", "s"."full_name", "s"."gender", "s"."level", "s"."normalized_full_name", "s"."normalizer_version", "s"."registration_type", "s"."school_name", "s"."school_year", "s"."section", "s"."status", "s"."updated_at"
FROM "students" AS "s"
WHERE "s"."deleted_at" IS NULL AND "s"."school_year" = @schoolYear AND "s"."cycle_code" = @cycleCode AND "s"."archived_at" IS NULL AND "s"."normalized_full_name" LIKE @pattern ESCAPE '\' AND "s"."section" = @section
ORDER BY "s"."section", "s"."full_name"
```

```text
[5/0] SEARCH s USING INDEX IX_students_section_cycle_code_school_year (section=? AND cycle_code=? AND school_year=?)
[53/0] USE TEMP B-TREE FOR RIGHT PART OF ORDER BY
```

### 6.6 `EfStudentRepository.SearchAsync(code: "4567")` (وسط الرمز)

```sql
SELECT "s"."id", "s"."archived_at", "s"."birth_date", "s"."birth_place", "s"."code", "s"."created_at", "s"."cycle_code", "s"."deleted_at", "s"."family_name", "s"."full_name", "s"."gender", "s"."level", "s"."normalized_full_name", "s"."normalizer_version", "s"."registration_type", "s"."school_name", "s"."school_year", "s"."section", "s"."status", "s"."updated_at"
FROM "students" AS "s"
WHERE "s"."deleted_at" IS NULL AND "s"."school_year" = @schoolYear AND "s"."cycle_code" = @cycleCode AND "s"."archived_at" IS NULL AND "s"."code" LIKE @pattern ESCAPE '\'
ORDER BY "s"."section", "s"."full_name"
```

```text
[4/0] SEARCH s USING INDEX IX_students_school_year_cycle_code_section (school_year=? AND cycle_code=?)
[50/0] USE TEMP B-TREE FOR RIGHT PART OF ORDER BY
```

### 6.7 `EfStudentRepository.SearchAsync(className: "1AC-1")`

```sql
SELECT "s"."id", "s"."archived_at", "s"."birth_date", "s"."birth_place", "s"."code", "s"."created_at", "s"."cycle_code", "s"."deleted_at", "s"."family_name", "s"."full_name", "s"."gender", "s"."level", "s"."normalized_full_name", "s"."normalizer_version", "s"."registration_type", "s"."school_name", "s"."school_year", "s"."section", "s"."status", "s"."updated_at"
FROM "students" AS "s"
WHERE "s"."deleted_at" IS NULL AND "s"."school_year" = @schoolYear AND "s"."cycle_code" = @cycleCode AND "s"."archived_at" IS NULL AND "s"."section" = @section
ORDER BY "s"."section", "s"."full_name"
```

```text
[4/0] SEARCH s USING INDEX IX_students_section_cycle_code_school_year (section=? AND cycle_code=? AND school_year=?)
[49/0] USE TEMP B-TREE FOR RIGHT PART OF ORDER BY
```

### 6.8 `EfStudentRepository.GetByCodeAsync("G134567005")`

```sql
SELECT "s"."id", "s"."archived_at", "s"."birth_date", "s"."birth_place", "s"."code", "s"."created_at", "s"."cycle_code", "s"."deleted_at", "s"."family_name", "s"."full_name", "s"."gender", "s"."level", "s"."normalized_full_name", "s"."normalizer_version", "s"."registration_type", "s"."school_name", "s"."school_year", "s"."section", "s"."status", "s"."updated_at"
FROM "students" AS "s"
WHERE "s"."deleted_at" IS NULL AND "s"."code" = @code AND "s"."school_year" = @schoolYear AND "s"."cycle_code" = @cycleCode
LIMIT 1
```

```text
[4/0] SEARCH s USING INDEX IX_students_code_school_year (code=? AND school_year=?)
```

### 6.9 `EfStudentRepository.GetByStatusAsync(searchTerm: "4567")`

**الاستعلام #1 (ملخّص الوضعيات):**
```sql
SELECT "s"."status" AS "Status", COUNT(*) AS "Count"
FROM "students" AS "s"
WHERE "s"."deleted_at" IS NULL AND "s"."school_year" = @schoolYear AND "s"."cycle_code" = @cycleCode AND "s"."archived_at" IS NULL
GROUP BY "s"."status"
```
```text
[7/0] SEARCH s USING INDEX IX_students_school_year_cycle_code_status (school_year=? AND cycle_code=?)
```

**الاستعلام #2 (الصفوف غير النشطة المطابقة):**
```sql
SELECT "s"."id", "s"."archived_at", "s"."birth_date", "s"."birth_place", "s"."code", "s"."created_at", "s"."cycle_code", "s"."deleted_at", "s"."family_name", "s"."full_name", "s"."gender", "s"."level", "s"."normalized_full_name", "s"."normalizer_version", "s"."registration_type", "s"."school_name", "s"."school_year", "s"."section", "s"."status", "s"."updated_at"
FROM "students" AS "s"
WHERE "s"."deleted_at" IS NULL AND "s"."school_year" = @schoolYear AND "s"."cycle_code" = @cycleCode AND "s"."archived_at" IS NULL AND "s"."status" IN (@nonActive1, @nonActive2, @nonActive3, @nonActive4) AND ("s"."full_name" LIKE @pattern ESCAPE '\' OR "s"."code" LIKE @pattern ESCAPE '\')
ORDER BY "s"."section", "s"."full_name"
```
```text
[4/0] SEARCH s USING INDEX IX_students_school_year_cycle_code_section (school_year=? AND cycle_code=?)
[72/0] USE TEMP B-TREE FOR RIGHT PART OF ORDER BY
```

## 7. خلاصة القرار المبني على القياس

1. **لا حاجة إلى إضافة فهرس جديد للبحث أو تغيير مطابقة وسط الرمز:** عند حجم المرجع (`3,000` تلميذ في سلك واحد وسط `7,050` صفًا مشفّرًا بـ SQLCipher/WAL)، يبلغ التحميل الأولي للائحة `45.07 ms`، وتبقى التصفية والفرز العربي التفاعليان في الذاكرة بين `0.12 ms` و`5.74 ms` (ووسط الرمز `0.40 ms` في الذاكرة و`3.53 ms` مباشرةً عبر المستودع).
2. **فهرس `IX_students_school_year_cycle_code_normalized_full_name` غير مستخدم فعليًا في `SearchAsync(name)`:** تُظهر خطة الاستعلام أن SQLite لا يستخدم هذا الفهرس مع `LIKE @pattern ESCAPE '\'` الممرَّر كمعامل، بل يكتفي بـ `IX_students_school_year_cycle_code_section (school_year=? AND cycle_code=?)` في `4.52 ms`. كما تفوت `SearchAsync(name)` الصفوف القديمة الخالية من `normalized_full_name` (`0/5`) ما لم يُستكمل تطبيعها أو يُستخدم مسار `StudentListQuery`.
3. **أولوية التحسين الحقيقية إذا ظهرت لاحقًا تحت كتابة مكثّفة ليست فهرسًا على `students`:** ذيل الزمن المتزامن (`P95 = 921–2,374 ms` مع `0` أخطاء) يستحق قياس زمن فتح الاتصال وتنفيذ الاستعلام منفصلين أثناء الكتابة.
