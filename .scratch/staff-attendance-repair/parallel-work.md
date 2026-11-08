# تقسيم التنفيذ المتوازي

## روابط التنسيق

- A: <t3-thread://v2/a7f0d9de-d269-4786-8d43-dc5d033c6c5f/thread:delegated-task:command%3Amcp%3A0eddb09c-94a9-482a-86a9-242e7659f4a3%3Adelegate-task%3A04ff8658-8777-4892-b87d-1dd6a1e442a7>
- B: <t3-thread://v2/a7f0d9de-d269-4786-8d43-dc5d033c6c5f/thread:delegated-task:command%3Amcp%3A0eddb09c-94a9-482a-86a9-242e7659f4a3%3Adelegate-task%3Adcb96742-5ae8-417c-9c43-251e21ae6ece>
  - threadId: thread:delegated-task:command%3Amcp%3A0eddb09c-94a9-482a-86a9-242e7659f4a3%3Adelegate-task%3Adcb96742-5ae8-417c-9c43-251e21ae6ece
  - taskId: node:delegated-task:command%3Amcp%3A0eddb09c-94a9-482a-86a9-242e7659f4a3%3Adelegate-task%3Adcb96742-5ae8-417c-9c43-251e21ae6ece
- C: <t3-thread://v2/a7f0d9de-d269-4786-8d43-dc5d033c6c5f/thread:delegated-task:command%3Amcp%3A0eddb09c-94a9-482a-86a9-242e7659f4a3%3Adelegate-task%3A87cc4f47-841a-4da6-991c-ac21f4efa6a3>
  - threadId: thread:delegated-task:command%3Amcp%3A0eddb09c-94a9-482a-86a9-242e7659f4a3%3Adelegate-task%3A87cc4f47-841a-4da6-991c-ac21f4efa6a3
  - taskId: node:delegated-task:command%3Amcp%3A0eddb09c-94a9-482a-86a9-242e7659f4a3%3Adelegate-task%3A87cc4f47-841a-4da6-991c-ac21f4efa6a3

بتوجيه المستخدم، يُنفَّذ العمل بثلاثة وكلاء antipadar35، جميعهم Gemini 3.8 Flash، thinking_level=high.
هذا التقسيم يحدّث بند المنفذ الوحيد في التكليف الأول، ولا يغير معايير القبول في spec.md.

## المسار A: التطبيق وقواعد العمل

الوكيل الأصلي يملك StaffAttendanceService.cs وCompensationService.cs وDailyReportService.cs
وStaffOptions.cs وStaffServiceContracts.cs وStaffPorts.cs وأي مساعد تطبيقي جديد لازم،
وتسجيلات DI اللازمة، واختبارات Pencil2.Application.Tests/Staff.
هو المالك الوحيد للملفات المشتركة الخاصة بالعقود والمنافذ.

يكتب backend-coordination.md بالتوقيعات المطلوبة من المستودعات وخطة معاملة التسوية،
ثم backend-report.md بنتائج اختبارات Application والملاحظات المتبقية.

## المسار B: الواجهة

يملك StaffAttendanceViewModel.cs وViews/StaffAttendanceView.xaml وملفات الموارد
وPencil2.App.Tests/Staff. ينفذ المعاينة والإلغاء ومنع النتائج القديمة والإقرار اليدوي
وتوضيح عدادات السجلات والتواريخ وأخطاء التصفية، وفق العقود التي يملكها A.
حقل الطلب المتفق عليه: AcknowledgeNoTimetable (bool، الافتراضي false).
التقرير: ui-report.md.

## المسار C: التخزين واختبارات التكامل

يملك EfStaffAttendanceRepository.cs وEfCompensationRepository.cs وأي مساعد تخزين
جديد لازم، واختبارات Pencil2.Infrastructure.Tests الخاصة بالحضور والتعويضات.
ينفذ منع التداخل عند الإضافة والتعديل، وفحص وجود السجل وسنة البيانات، والمعاملات
الحقيقية، ومنافذ تسوية التعويضات المطلوبة من A، واختبارات قاعدة بيانات حقيقية.
لا يغير العقود مباشرة؛ ينسق توقيعاتها مع A عبر backend-coordination.md أو الرسائل.
التقرير: persistence-report.md.

## ضوابط العمل

- لا تغيير لملفات مسار آخر دون تنسيق واضح. لا إعادة ضبط أو حذف أو التزام بتعديلات المستخدم.
- النسخة المرجعية قبل العمل في baseline/؛ لا تستخدم HEAD وحده لتحديد تغييرات هذا التكليف.
- لا تشغيل متزامن لبناء الحل أو المجموعة الكاملة من الاختبارات. كل مسار يختبر مشروعه فقط
  بعد استقرار اعتمادياته، ويترك فحص الحل الكامل للمراجع.
- لا وكلاء إضافيين. المراجع الرئيسي يجمع النتائج ويعيد التحقق بنفسه.
- أي تغييرات كُتبت قبل التقسيم تُحفظ؛ المالك الجديد يكمل من حالتها الحالية.
