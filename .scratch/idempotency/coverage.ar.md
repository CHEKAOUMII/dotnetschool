# نبراس — تغطية منع تكرار العمليات على سطح المكتب والخادم

جرد 12 ديسمبر 2026 وفق [الخطة](spec.md) و[الجرد الأولي](../../docs/reviews/nibras-phase-4-handoff-2026-12-12.ar.md). راجع [نتائج التجارب وحدود الاسترداد](verification.ar.md) قبل التعميم.

عدّ الاختبار [OperationInventoryPostgreSqlTests](../../dotnet/tests/Pencil2.Server.Tests/OperationInventoryPostgreSqlTests.cs) التسجيلات الفعلية في `EndpointDataSource`، بما فيها التسجيلات خارج مجلد Endpoints ومسارات ملفات المؤسسة المولّدة. وجد 128 عنوانًا بأفعال POST وPUT وDELETE وPATCH. منها 94 عنوانًا محميًا تمثل 93 عملية منطقية، لأن عنوانَي الغياب اليومي يشتركان في مفتاح واحد. هناك 70 عنوان Filter و24 عنوان Handler و34 استثناءً مفصّلًا أدناه. أصبح اختيار النمط إلزاميًا وألغي AfterHandler.

## قراءة الجدول

- يتكون مفتاح كل عملية محمية من المستخدم والاسم الوارد في الجدول و`X-Operation-Id`. تشمل البصمة السلك وسنة الجلسة والأمر المرتبط بالطلب وقيم المسار والاستعلام، ومنها سنة البيانات. يسبق فحص القدرة استرجاع الرد. يرفض الخادم اختلاف البصمة بعد النجاح. البصمة الداخلية للعميل تخص قراره بإعادة الإرسال، ويستخدم فحص المسودة بصمة الإيصال المتفق عليها مع الخادم.
- في Filter يشمل نطاق المعاملة الحجز والكتابة والرد. تستخدم الأرشفة معاملة فورية. في Handler يسبق الحجز معاملة المعالج التي تجمع الكتابة والرد. عدّ التسجيل وحده لا يقيس أثر الفشل.
- «مشتركة» تعني مسار العميل العام. الحد الافتراضي إعادتان بعد الإرسال الأول. يوقف [العدّاء](../../dotnet/src/Pencil2.App/Services/PilotIdempotentOperationRunner.cs) الإعادة التلقائية إذا تغيّر الطلب أو سقط الحجز المحلي، كما يثبت `OperationRetryTests`. يظل `EMPTY_RESPONSE` لردّ JSON بقيمة null غير مؤكد. عند استدعاء يدوي مختلف يستطيع العدّاء تدوير المعرّف، فلا تكفي هذه الآلية لعزل تغييرات نموذج كامل.
- «مسودة» تعني أن الطلب المعلّق مستقل عن التعديل اللاحق عند تفعيل حماية الإدخال. تُفحص النتيجة بعد إعادة الدخول دون تنفيذ تلقائي. «بوابة» تعني أن المستدعي يمرر المعرّف صراحة. يتطلب تثبيت الاستيراد مراعاة الحجز والسياج وفق ADR-0002، ولا يُعاد تشغيل دفعة مجهولة تلقائيًا.
- «عطل وعودة» يحيل إلى اختبار PostgreSQL 19 لفشل تسجيل النتيجة ثم المحاولة الناجحة وإعادة الطلب. «اختبار المجموعة» يغطي جوانب من مجموعة المسارات ولا يكفي لإثبات عطل مستقل لكل عنوان. «مفتوح» يعني غياب دليل تنفيذي خاص في هذا الجرد. تبقى تجربة العطل الفردية مفتوحة حيث لا يصرح الدليل بها.

## مراسلات الغياب — ما ثُبّت على العميل

الشاشة: مراسلات الغياب. المفاتيح: `correspondence.save` و`correspondence.save-batch` و`correspondence.mark-printed` و`correspondence.mark-printed-batch`. الحدود في المصدر الحالي: Filter للأربعة. القدرة: `AbsenceLettersWrite`.

عميل الشاشة، عبر `PilotCorrespondenceReader` و`CorrespondenceViewModel`:

- يعيد إرسال الطلب نفسه بالمعرّف نفسه بعد جسم `null` أو JSON تالف أو 5xx.
- يرفض إرسال مراسلة معدّلة بينما الطلب السابق غير مؤكد، ويبقي المعرّف معلّقًا.
- بعد رفض 422 يسمح بعملية مصحّحة بمعرّف جديد.
- عند تغيّر رمز الجلسة يسقط المعرّف المعلّق ولا يعيد إرساله للحساب الجديد.
- زر الحفظ يُعطَّل أثناء الانشغال، واستدعاء حفظ ثانٍ أثناء الطلب الأول لا يرسل طلبًا ثانيًا.
- الطباعة الجماعية لا تفتح مربع الحوار إذا لم يتأكد الحفظ، وتعيد الحفظ بالمعرّف نفسه.
- إلغاء مربع الحوار لا يسجّل الطباعة، وإعادة الطباعة لا تعيد الحفظ.
- إذا رمى مربع الحوار، لا يُسجَّل «مطبوع» ولا يُعاد إرسال أمر الطباعة تلقائيًا.
- إذا تأكد الحوار وفشل تسجيل الطباعة، تعيد المحاولة تسجيل الطباعة فقط بالمعرّف نفسه، دون حفظ جديد ودون حوار جديد.
- رسالة النجاح تقول إن التسجيل تم بعد تأكيد الحوار، وإن خروج الورق من الطابعة غير مؤكد في التطبيق.

نجحت الحالات الاثنتا عشرة في `CorrespondenceIdempotencyTests` وأربع حالات في `CorrespondenceReadSliceAppTests` ضمن جولة اختبارات سطح المكتب. استُخدم HTTP محاكى.

| الاختبار | ما يثبته |
|---|---|
| `ASessionChangeInsidePrintDialogCannotRegisterPrintingForAnotherAccount` | تبديل الحساب داخل الحوار يمنع تسجيل طباعة الدفعة للحساب الآخر |
| `RetrySendsTheOriginalBodyEvenWhenTheFormChangesDuringTransport` | تطابق الطلب والمعرّف حتى عند تحرير النموذج أثناء النقل |
| `MissingOrIncompleteIdentifiersAndFalsePrintAcknowledgementStayUnconfirmed` | رفض تأكيد ناقص وحفظ المعرّف للمراجعة |
| `SessionSwitchDuringRetryStopsTheOldWrite` | توقف طلب الجلسة السابقة قبل الإرسال الثاني |
| `NullJsonAndCorruptBodyKeepOperationIdAndBlockALaterEdit` | جسم `null` ثم JSON تالف يبقيان المعرّف، والتعديل اللاحق لا يُرسل |
| `PermanentRejectionAllowsACorrectedLetterWithANewOperationId` | الرفض النهائي يحرر المعرّف لعملية مصحّحة |
| `AccountSwitchDropsTheUnresolvedOperationId` | تبديل رمز الجلسة لا يعيد المعرّف السابق |
| `SaveCommandIgnoresAnOverlappingClick` | النقرة المتداخلة لا ترسل حفظًا ثانيًا |
| `UnconfirmedBatchSaveDoesNotOpenThePrintDialog` | فشل الحفظ الجماعي لا يفتح الطباعة ويعيد المعرّف نفسه |
| `CancelledPrintDoesNotMarkAndALaterPrintDoesNotSaveAgain` | الإلغاء لا يسجّل الطباعة ولا يعيد الحفظ |
| `UncertainPrintDialogIsNotSentAgain` | فشل الحوار لا يُعاد تلقائيًا ولا يسجّل الطباعة |
| `UnconfirmedPrintRegistrationRetriesTheMarkWithoutAnotherPrintOrSave` | إعادة المحاولة تسجّل الطباعة فقط |


## العناوين المحمية

| الطريقة والعنوان | المفتاح المنطقي | الشاشة | المعاملة | المحاولة | الدليل |
|---|---|---|---|---|---|
| `DELETE /api/v1/absences/students/{id:long}` | `absences.annual.delete` | الغياب السنوي | Filter | مشتركة | [عطل وعودة][OfficeReplayPostgreSqlTests] |
| `POST /api/v1/absences/students/delete-year` | `absences.annual.delete-year` | الغياب السنوي | Filter | مشتركة | [عطل وعودة][OfficeReplayPostgreSqlTests] |
| `POST /api/v1/absences/students/save` | `absences.annual.save` | الغياب السنوي | Filter | مشتركة | [عطل وعودة][OfficeReplayPostgreSqlTests] |
| `POST /api/v1/absences/daily-save` | `absences.daily-save` | الغياب اليومي | Filter | مسودة أو مشتركة | [تزامن واسترجاع][OperationReplayPhase2PostgreSqlAcceptanceTests] |
| `POST /api/v1/absences/daily-save-checked` | `absences.daily-save` | الغياب اليومي | Filter | مسودة أو مشتركة | [تزامن واسترجاع][OperationReplayPhase2PostgreSqlAcceptanceTests] |
| `POST /api/v1/absences/historical-correct` | `absences.historical-correct` | تصحيح غياب سابق | Handler | مشتركة | [تصحيح ورمز][SecurityAndCorrectionRegressionTests] |
| `POST /api/v1/admin/users` | `admin.users.create` | إدارة الحسابات | Filter | مشتركة | [عطل وعودة][AccountReplayPostgreSqlTests] |
| `PUT /api/v1/admin/users/{userId:long}/disabled` | `admin.users.disabled` | إدارة الحسابات | Filter | مشتركة | [عطل وعودة][AccountReplayPostgreSqlTests] |
| `PUT /api/v1/admin/users/{userId:long}/profile` | `admin.users.profile` | إدارة الحسابات | Filter | مشتركة | [عطل وعودة][AccountReplayPostgreSqlTests] |
| `POST /api/v1/admin/users/{userId:long}/reset-password` | `admin.users.reset-password` | إدارة الحسابات | Filter | مشتركة | [عطل وعودة][AccountReplayPostgreSqlTests] |
| `POST /api/v1/admin/users/{userId:long}/revoke-sessions` | `admin.users.revoke-sessions` | إدارة الحسابات | Filter | مشتركة | [عطل وعودة][AccountReplayPostgreSqlTests] |
| `PUT /api/v1/admin/users/{userId:long}/role` | `admin.users.role` | إدارة الحسابات | Filter | مشتركة | [عطل وعودة][AccountReplayPostgreSqlTests] |
| `POST /api/v1/calendar/years/{year}/transition` | `calendar.year-transition` | السنة الدراسية | Filter | بوابة | [عطل وعودة][ConfigurationReplayPostgreSqlTests] |
| `POST /api/v1/correspondence/letters/{id:long}/mark-printed` | `correspondence.mark-printed` | تعليم مراسلة مطبوعة | Filter | مراسلات | [عطل وعودة][CorrespondenceReplayPostgreSqlTests] |
| `POST /api/v1/correspondence/letters/mark-printed-batch` | `correspondence.mark-printed-batch` | تسجيل طباعة الدفعة | Filter | مراسلات | [عطل وعودة][CorrespondenceReplayPostgreSqlTests] |
| `POST /api/v1/correspondence/letters` | `correspondence.save` | مراسلات الغياب | Filter | مراسلات | [عطل وعودة][CorrespondenceReplayPostgreSqlTests] |
| `POST /api/v1/correspondence/letters/batch` | `correspondence.save-batch` | طباعة مراسلات الغياب | Filter | مراسلات | [عطل وعودة][CorrespondenceReplayPostgreSqlTests] |
| `POST /api/v1/councils/class-council/approve` | `councils.approve` | مجلس القسم | Handler | مشتركة | [اختبار المجموعة][ClassCouncilOverviewTests] |
| `POST /api/v1/councils/class-council/review` | `councils.review` | مجلس القسم | Handler | مشتركة | [اختبار المجموعة][ClassCouncilOverviewTests] |
| `POST /api/v1/councils/class-council/revise` | `councils.revise` | مجلس القسم | Handler | مشتركة | [تراجع وإعادة آليان][ClassCouncilOverviewTests] |
| `POST /api/v1/grades/exam-paper-tracking/correct` | `exam-paper-tracking.correct` | تتبع أوراق الامتحان | Filter | مشتركة | [اختبار المجموعة][GradeSheetOverviewFacadeTests] |
| `POST /api/v1/grades/exam-paper-tracking/record` | `exam-paper-tracking.record` | تتبع أوراق الامتحان | Filter | مشتركة | [اختبار المجموعة][GradeSheetOverviewFacadeTests] |
| `POST /api/v1/grades/store/correct` | `grades.store.correct` | مسك النقط | Handler | مشتركة | [عطل وعودة][GradeCorrectionReplayPostgreSqlTests] |
| `DELETE /api/v1/grades/store/{id:int}` | `grades.store.delete` | مسك النقط | Filter | مشتركة | [عطل وعودة][GradeReplayPostgreSqlTests] |
| `POST /api/v1/grades/store/reassign-teacher` | `grades.store.reassign-teacher` | مسك النقط | Filter | مشتركة | [عطل وعودة][GradeReplayPostgreSqlTests] |
| `POST /api/v1/grades/store/resolve-teacher` | `grades.store.resolve-teacher` | مسك النقط | Handler | مشتركة | [عطل وعودة][GradeCorrectionReplayPostgreSqlTests] |
| `POST /api/v1/grades/store/save` | `grades.store.save` | مسك النقط | Filter | مشتركة | [عطل وعودة][GradeReplayPostgreSqlTests] |
| `POST /api/v1/grades/store/save-many` | `grades.store.save-many` | مسك النقط | Filter | مسودة أو مشتركة | [عطل وعودة][GradeReplayPostgreSqlTests] |
| `POST /api/v1/grades/store/teacher-correct` | `grades.store.teacher-correct` | مسك النقط | Handler | مشتركة | [عطل وعودة][GradeCorrectionReplayPostgreSqlTests] |
| `POST /api/v1/imports/commit` | `imports.commit` | مركز الاستيراد | Handler | بوابة | [تراجع وإعادة آليان][ImportCenterEndpointsTests] |
| `POST /api/v1/imports/departed-status` | `imports.departed-status` | وضعية المغادرين | Filter | بوابة | [عطل وعودة][GradeReplayPostgreSqlTests] |
| `PUT /api/v1/imports/fet-mappings/section-mappings` | `imports.fet-mappings.section-mapping.upsert` | مطابقات FET | Handler | مشتركة | [عطل وعودة][HandlerReplayPostgreSqlTests] |
| `PUT /api/v1/imports/fet-mappings/subject-aliases` | `imports.fet-mappings.subject-alias.upsert` | مطابقات FET | Handler | مشتركة | [عطل وعودة][HandlerReplayPostgreSqlTests] |
| `POST /api/v1/imports/grades/{batchId:int}/undo` | `imports.grades.undo` | التراجع عن استيراد النقط | Filter | بوابة | [عطل وعودة][GradeReplayPostgreSqlTests] |
| `POST /api/v1/imports/massar-roster/commit` | `imports.massar-roster.commit` | معاينة لوائح مسار | Handler | بوابة | [حجز وتزامن][OfficeWriteRacePostgreSqlTests] |
| `POST /api/v1/staff/inspectors/remove` | `inspectors.remove` | المفتشون | Filter | مشتركة | [اختبار المجموعة][Phase2PostgreSqlAcceptanceTests] |
| `POST /api/v1/staff/inspectors/save` | `inspectors.save` | المفتشون | Filter | مشتركة | [نطاق وتعارض][OperationScopePostgreSqlTests] |
| `POST /api/v1/orientation/approve` | `orientation.approve` | التوجيه | Filter | مشتركة | [عطل وعودة][AcademicReplayPostgreSqlTests] |
| `POST /api/v1/orientation/choices` | `orientation.choices` | التوجيه | Filter | مشتركة | [عطل وعودة][AcademicReplayPostgreSqlTests] |
| `POST /api/v1/orientation/reopen` | `orientation.reopen` | التوجيه | Filter | مشتركة | [عطل وعودة][AcademicReplayPostgreSqlTests] |
| `POST /api/v1/roster/archive/students` | `roster.archive.student` | الأرشفة | Filter | مشتركة | [عطل وعودة][OfficeReplayPostgreSqlTests] |
| `POST /api/v1/roster/archive/teachers` | `roster.archive.teacher` | الأرشفة | Filter | مشتركة | [عطل وعودة][OfficeReplayPostgreSqlTests] |
| `POST /api/v1/correspondence/school-files/adopt` | `school-files.adopt` | مراسلات ملفات الوصول والمغادرة | Filter | مشتركة | [اختبار المجموعة][SchoolFileEndpointsTests] |
| `POST /api/v1/correspondence/school-files/correct` | `school-files.correct` | مراسلات ملفات الوصول والمغادرة | Filter | مشتركة | [اختبار المجموعة][SchoolFileEndpointsTests] |
| `POST /api/v1/correspondence/school-files/dispatch` | `school-files.dispatch` | مراسلات ملفات الوصول والمغادرة | Filter | مشتركة | [اختبار المجموعة][SchoolFileEndpointsTests] |
| `POST /api/v1/correspondence/school-files/prepare` | `school-files.prepare` | مراسلات ملفات الوصول والمغادرة | Filter | مشتركة | [اختبار المجموعة][SchoolFileEndpointsTests] |
| `POST /api/v1/correspondence/school-files/receive` | `school-files.receive` | مراسلات ملفات الوصول والمغادرة | Filter | مشتركة | [اختبار المجموعة][SchoolFileEndpointsTests] |
| `PUT /api/v1/settings/kv/{key}` | `settings.kv.set` | إعدادات مفتاح/قيمة | Filter | مشتركة | [عطل وعودة][ConfigurationReplayPostgreSqlTests] |
| `PUT /api/v1/settings/school-identity` | `settings.school-identity` | هوية المؤسسة | Filter | مشتركة | [اختبار المجموعة][Phase2PostgreSqlAcceptanceTests] |
| `DELETE /api/v1/staff/attendance/{id:int}` | `staff.attendance.delete` | حضور الموظفين | Filter | مشتركة | [عطل وعودة][OfficeReplayPostgreSqlTests] |
| `POST /api/v1/staff/attendance/save` | `staff.attendance.save` | حضور الموظفين | Filter | مشتركة | [عطل وعودة][OfficeReplayPostgreSqlTests] |
| `PUT /api/v1/staff/attendance/update` | `staff.attendance.update` | حضور الموظفين | Filter | مشتركة | [عطل وعودة][OfficeReplayPostgreSqlTests] |
| `POST /api/v1/staff/compensation/toggle` | `staff.compensation.toggle` | التعويضات | Filter | مشتركة | [اختبار المجموعة][StaffOperationsEndpointsTests] |
| `POST /api/v1/staff/daily-report/notes` | `staff.daily-report.notes.create` | التقرير اليومي | Filter | مشتركة | [اختبار المجموعة][StaffOperationsEndpointsTests] |
| `DELETE /api/v1/staff/daily-report/notes/{noteKey}` | `staff.daily-report.notes.delete` | التقرير اليومي | Filter | مشتركة | [اختبار المجموعة][StaffOperationsEndpointsTests] |
| `PUT /api/v1/staff/daily-report/notes/{noteKey}` | `staff.daily-report.notes.update` | التقرير اليومي | Filter | مشتركة | [اختبار المجموعة][StaffOperationsEndpointsTests] |
| `PUT /api/v1/staff/minutes/layout` | `staff.minutes.layout.save` | محاضر الموظفين | Filter | مشتركة | [اختبار المجموعة][StaffOperationsEndpointsTests] |
| `POST /api/v1/staff/work-certificates/issue` | `staff.work-certificates.issue` | شواهد العمل | Filter | مشتركة | [اختبار المجموعة][StaffOperationsEndpointsTests] |
| `POST /api/v1/staff/work-certificates/remove` | `staff.work-certificates.remove` | شواهد العمل | Filter | مشتركة | [اختبار المجموعة][StaffOperationsEndpointsTests] |
| `POST /api/v1/settings/stage-rules/coefficients/reset` | `stage-rules.coeff.reset` | قواعد المرحلة | Filter | مشتركة | [عطل وعودة][AcademicReplayPostgreSqlTests] |
| `POST /api/v1/settings/stage-rules/coefficients/upsert` | `stage-rules.coeff.upsert` | قواعد المرحلة | Filter | مشتركة | [عطل وعودة][AcademicReplayPostgreSqlTests] |
| `POST /api/v1/settings/stage-rules/exam-counts/reset` | `stage-rules.exam-count.reset` | قواعد المرحلة | Filter | مشتركة | [عطل وعودة][AcademicReplayPostgreSqlTests] |
| `POST /api/v1/settings/stage-rules/exam-counts/upsert` | `stage-rules.exam-count.upsert` | قواعد المرحلة | Filter | مشتركة | [عطل وعودة][AcademicReplayPostgreSqlTests] |
| `POST /api/v1/settings/stage-rules/labels/reset` | `stage-rules.label.reset` | قواعد المرحلة | Filter | مشتركة | [عطل وعودة][AcademicReplayPostgreSqlTests] |
| `POST /api/v1/settings/stage-rules/labels/update` | `stage-rules.label.update` | قواعد المرحلة | Filter | مشتركة | [عطل وعودة][AcademicReplayPostgreSqlTests] |
| `POST /api/v1/settings/stage-rules/weights/reset` | `stage-rules.weight.reset` | قواعد المرحلة | Filter | مشتركة | [عطل وعودة][AcademicReplayPostgreSqlTests] |
| `POST /api/v1/settings/stage-rules/weights/upsert` | `stage-rules.weight.upsert` | قواعد المرحلة | Filter | مشتركة | [عطل وعودة][AcademicReplayPostgreSqlTests] |
| `POST /api/v1/student-profile/issuance/prepare` | `student-profile.issuance.prepare` | ملف التلميذ — إصدار | Filter | مشتركة | [عطل وعودة][OperationScopePostgreSqlTests] |
| `POST /api/v1/student-profile/risk-snapshot` | `student-profile.risk-snapshot` | ملف التلميذ | Handler | مشتركة | [عطل وعودة][HandlerReplayPostgreSqlTests] |
| `POST /api/v1/student-profile/tabs/save` | `student-profile.tabs.save` | ملف التلميذ | Handler | مشتركة | [عطل وعودة][HandlerReplayPostgreSqlTests] |
| `POST /api/v1/students/access-codes/output-audit` | `students.access-codes.audit` | رموز ولوج التلاميذ | Filter | مشتركة | [إعادة آلية][StudentAccessOutputEndpointsTests] |
| `POST /api/v1/students/files/bulk` | `students.files.bulk` | ملفات التلاميذ | Handler | مشتركة | [اختبار المجموعة][StudentManagementEndpointsTests] |
| `POST /api/v1/students/files/correct` | `students.files.correct` | ملفات التلاميذ | Handler | مشتركة | [اختبار المجموعة][StudentManagementEndpointsTests] |
| `POST /api/v1/students/files/toggle` | `students.files.toggle` | ملفات التلاميذ | Handler | مشتركة | [اختبار المجموعة][StudentManagementEndpointsTests] |
| `POST /api/v1/students/movements/correct` | `students.movements.correct` | حركات التلاميذ | Handler | مشتركة | [اختبار المجموعة][StudentManagementEndpointsTests] |
| `POST /api/v1/students/movements/record` | `students.movements.record` | حركات التلاميذ | Handler | مسودة أو مشتركة | [مسودة وإعادة][DraftPostgreSqlTests] |
| `POST /api/v1/students/register/delete` | `students.register.delete` | تسجيل التلاميذ | Handler | مشتركة | [اختبار المجموعة][StudentManagementEndpointsTests] |
| `POST /api/v1/students/register/save` | `students.register.save` | تسجيل التلاميذ | Handler | مشتركة | [عطل وعودة][RosterReplayPostgreSqlTests] |
| `POST /api/v1/students/status/bulk-update` | `students.status.bulk-update` | وضعية التلاميذ | Handler | مشتركة | [اختبار المجموعة][StudentManagementEndpointsTests] |
| `PUT /api/v1/students/transfers/documents` | `students.transfers.documents` | انتقالات التلاميذ | Filter | مشتركة | [اختبار المجموعة][SchoolFileEndpointsTests] |
| `POST /api/v1/students/transfers/link` | `students.transfers.link` | انتقالات التلاميذ | Filter | مشتركة | [اختبار المجموعة][SchoolFileEndpointsTests] |
| `POST /api/v1/teachers/manage/add` | `teachers.add` | الأساتذة | Filter | مشتركة | [عطل وعودة][RosterReplayPostgreSqlTests] |
| `DELETE /api/v1/teachers/manage/affiliations` | `teachers.affiliations.delete` | انتماءات الأستاذ | Filter | مشتركة | [عطل وعودة][RosterReplayPostgreSqlTests] |
| `POST /api/v1/teachers/manage/affiliations/upsert` | `teachers.affiliations.upsert` | انتماءات الأستاذ | Filter | مشتركة | [عطل وعودة][RosterReplayPostgreSqlTests] |
| `PUT /api/v1/teachers/manage/assignments/decision` | `teachers.assignments.decision` | إسناد التدريس | Filter | مشتركة | [عطل وعودة][TeacherReplayPostgreSqlTests] |
| `POST /api/v1/teachers/manage/assignments/suggestions` | `teachers.assignments.suggestions` | إسناد التدريس | Filter | مشتركة | [عطل وعودة][TeacherReplayPostgreSqlTests] |
| `DELETE /api/v1/teachers/manage/{id:int}` | `teachers.delete` | الأساتذة | Filter | مشتركة | [عطل وعودة][TeacherReplayPostgreSqlTests] |
| `POST /api/v1/teachers/manage/delete-year` | `teachers.delete-year` | الأساتذة | Filter | مشتركة | [عطل وعودة][TeacherReplayPostgreSqlTests] |
| `PUT /api/v1/teachers/manage/profile` | `teachers.profile.save` | بطاقة الأستاذ | Filter | مشتركة | [عطل وعودة][TeacherReplayPostgreSqlTests] |
| `PUT /api/v1/teachers/manage/update` | `teachers.update` | الأساتذة | Filter | مشتركة | [عطل وعودة][RosterReplayPostgreSqlTests] |
| `POST /api/v1/timetable/redistribution/save` | `timetable.redistribution.save` | إعادة توزيع الحصص | Filter | مشتركة | [تزامن وإعادة آليان][TimetableRedistributionEndpointsTests] |
| `POST /api/v1/timetable/store/audit` | `timetable.store.audit` | استعمال الزمن | Handler | مشتركة | [عطل وعودة][HandlerReplayPostgreSqlTests] |
| `DELETE /api/v1/timetable/store/document` | `timetable.store.delete` | استعمال الزمن | Handler | مشتركة | [عطل وعودة][HandlerReplayPostgreSqlTests] |
| `PUT /api/v1/timetable/store/document` | `timetable.store.upsert` | استعمال الزمن | Handler | مشتركة | [عطل وعودة][HandlerReplayPostgreSqlTests] |

## العناوين خارج المرشّح

| الطريقة والعنوان | الأثر وسبب الاستثناء أو ما بقي |
|---|---|
| `POST /api/v1/auth/change-password` | تغيير كلمة المرور يعيد جلسة حسّاسة. يُتحقق بإعادة الدخول بعد ضياع الرد، دون تخزين كلمة المرور أو إعادة التغيير. اختُبر تجاهل الرد ثم تسجيل الدخول في AccountReplayPostgreSqlTests. |
| `POST /api/v1/auth/login` | بدء جلسة أو إنهاؤها. تُدار الرموز من خدمة الجلسات ويُعاد التحقق من المصادقة. |
| `POST /api/v1/auth/logout` | بدء جلسة أو إنهاؤها. تُدار الرموز من خدمة الجلسات ويُعاد التحقق من المصادقة. |
| `POST /api/v1/corrections/prepare` | رمز مرتبط بالسياق والأمر. أثبت GradeCorrectionReplayPostgreSqlTests عودته بعد التراجع واستهلاكه بعد النجاح. لا تُكرّر التصحيح بسبب انتهاء الرمز. |
| `POST /api/v1/drafts/access` | تحقق من حق استعادة المسودة وإيصال صاحبها، دون تنفيذ الكتابة. راجع DraftPostgreSqlTests. |
| `POST /api/v1/grades/exam-paper-tracking/screen` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/grades/periodic-sheets/screen` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/grades/results/screen` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/grades/store/list` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/grades/store/preview-reassignment` | معاينة بلا تثبيت للدفعة أو التعديل. |
| `POST /api/v1/grades/store/zero-grades` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/imports/leases/acquire` | حجز مؤقت مع سياج تنفيذ وفق ADR-0002. راجع OfficeWriteRacePostgreSqlTests. |
| `POST /api/v1/imports/leases/heartbeat` | تجديد الحجز لصاحبه وفق ADR-0002. راجع ImportCenterEndpointsTests. |
| `POST /api/v1/imports/leases/release` | تحرير الحجز وفق ADR-0002. لا يعيد تنفيذ التثبيت. |
| `POST /api/v1/imports/massar-roster/preview` | معاينة بلا تثبيت للدفعة أو التعديل. |
| `POST /api/v1/imports/preview` | معاينة بلا تثبيت للدفعة أو التعديل. |
| `POST /api/v1/imports/stage` | رفع مؤقت قبل التثبيت. يتحكم مسار التثبيت في تغيير السجلات. راجع ImportCenterEndpointsTests. |
| `POST /api/v1/roster/students/list` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/roster/students/search` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/staff/attendance/affected-sections` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/staff/attendance/impact` | حساب الأثر دون تثبيت. |
| `POST /api/v1/staff/attendance/query` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/staff/attendance/schedulable-dates` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/staff/attendance/schedule` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/staff/inspectors/query` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/student-profile/issuance/{id:int}/cancelled` | مفتاح المجال هو رقم الإصدار. الانتقال النهائي المتطابق يعيد الحالة، والمتعارض مرفوض. فُحص سجل تدقيق واحد عبر مضيفين في OperationScopePostgreSqlTests. |
| `POST /api/v1/student-profile/issuance/{id:int}/failed` | مفتاح المجال هو رقم الإصدار. الانتقال النهائي المتطابق يعيد الحالة، والمتعارض مرفوض. فُحص سجل تدقيق واحد عبر مضيفين في OperationScopePostgreSqlTests. |
| `POST /api/v1/student-profile/issuance/{id:int}/submitted` | مفتاح المجال هو رقم الإصدار. الانتقال النهائي المتطابق يعيد الحالة، والمتعارض مرفوض. فُحص سجل تدقيق واحد عبر مضيفين في OperationScopePostgreSqlTests. |
| `POST /api/v1/students/register/code-cycle-lookup` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/students/status/query` | استعلام أو قراءة شاشة باستخدام POST، دون كتابة مجال. |
| `POST /api/v1/teachers/manage/affiliations/audit` | التدقيق اليدوي مع التعديل. ملخص الوزارة تحت قفل للمعلم داخل المعاملة. تحقق RosterReplayPostgreSqlTests من أثر واحد عبر مضيفين. |
| `POST /api/v1/timetable/redistribution/grade-impact` | حساب أثر إعادة التوزيع دون حفظ. |
| `POST /monitor/login` | جلسة المراقبة التقنية المنفصلة. لا يُخزَّن رد المصادقة في سجل العمليات. |
| `POST /monitor/logout` | جلسة المراقبة التقنية المنفصلة. لا يُخزَّن رد المصادقة في سجل العمليات. |

[RosterReplayPostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/RosterReplayPostgreSqlTests.cs
[StudentManagementEndpointsTests]: ../../dotnet/tests/Pencil2.Server.Tests/StudentManagementEndpointsTests.cs
[DraftPostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/DraftPostgreSqlTests.cs
[SchoolFileEndpointsTests]: ../../dotnet/tests/Pencil2.Server.Tests/SchoolFileEndpointsTests.cs
[TeacherReplayPostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/TeacherReplayPostgreSqlTests.cs
[OfficeReplayPostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/OfficeReplayPostgreSqlTests.cs
[GradeReplayPostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/GradeReplayPostgreSqlTests.cs
[OperationReplayPhase2PostgreSqlAcceptanceTests]: ../../dotnet/tests/Pencil2.Server.Tests/OperationReplayPhase2PostgreSqlAcceptanceTests.cs
[SecurityAndCorrectionRegressionTests]: ../../dotnet/tests/Pencil2.Server.Tests/SecurityAndCorrectionRegressionTests.cs
[AcademicReplayPostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/AcademicReplayPostgreSqlTests.cs
[ImportCenterEndpointsTests]: ../../dotnet/tests/Pencil2.Server.Tests/ImportCenterEndpointsTests.cs
[OfficeWriteRacePostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/OfficeWriteRacePostgreSqlTests.cs
[ConfigurationReplayPostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/ConfigurationReplayPostgreSqlTests.cs
[Phase2PostgreSqlAcceptanceTests]: ../../dotnet/tests/Pencil2.Server.Tests/Phase2PostgreSqlAcceptanceTests.cs
[CorrespondenceReplayPostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/CorrespondenceReplayPostgreSqlTests.cs
[GradeSheetOverviewFacadeTests]: ../../dotnet/tests/Pencil2.Server.Tests/GradeSheetOverviewFacadeTests.cs
[StudentAccessOutputEndpointsTests]: ../../dotnet/tests/Pencil2.Server.Tests/StudentAccessOutputEndpointsTests.cs
[OperationScopePostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/OperationScopePostgreSqlTests.cs
[TimetableRedistributionEndpointsTests]: ../../dotnet/tests/Pencil2.Server.Tests/TimetableRedistributionEndpointsTests.cs
[ClassCouncilOverviewTests]: ../../dotnet/tests/Pencil2.Server.Tests/ClassCouncilOverviewTests.cs
[StaffOperationsEndpointsTests]: ../../dotnet/tests/Pencil2.Server.Tests/StaffOperationsEndpointsTests.cs
[HandlerReplayPostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/HandlerReplayPostgreSqlTests.cs
[AccountReplayPostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/AccountReplayPostgreSqlTests.cs
[GradeCorrectionReplayPostgreSqlTests]: ../../dotnet/tests/Pencil2.Server.Tests/GradeCorrectionReplayPostgreSqlTests.cs
