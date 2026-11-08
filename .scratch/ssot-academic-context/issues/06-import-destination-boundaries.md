# 06 — ربط وجهة الاستيراد بالشريط وحدود المعاينة

Status: ready-for-agent
Type: task
Blocked by: 02, 03

## التنفيذ

- احتفظ بمقارنة بيانات الملف بالوجهة والسياسات المختلفة لـNotesCC/PPR/FET.
  استبدل واجهة switch-and-resume داخل صفحة الاستيراد بإرشاد اختيار السنة
  والسلك من الشريط؛ ابحث عن مسارات الملف الفردي والدفعات معًا.
- عند تغيير سياق الجلسة/المستخدم، أبطل المعاينات pending المناسبة دون إزالة
  stage قيد الحفظ أو تعطيل ضمانات claim/complete/expiration.
- عند commit برمز، تحقق من هوية المالك والسلك الحالي إضافة إلى الصلاحية
  وفحص إغلاق السنة وبصمة المصدر وإعادة التحقق الموجودة.
- اجعل أي رمز قديم يفشل دون كتابة ودون إعادة توجيه صفوفه إلى سياق جديد.
  استخدم عقود خطأ/توطين موجودة أو أضف عقدًا واضحًا إذا اقتضى المسار.
- حافظ على حمايات مراجعة تغييرات النقط واستبدال FET والتعامل الذري مع الحفظ.

## القبول

- لا يستطيع زر داخل صفحة الاستيراد تغيير الجلسة؛ يظهر مسار الشريط بوضوح.
- معاينة ثم تبديل سنة/سلك أو مستخدم لا تسمح بحفظ الرمز السابق، ومعاينة
  جديدة تحفظ في وجهتها. لا تُكسر اختبارات الإلغاء والانتهاء والحفظ المكرر.

## Comments

هذا يختار سياسة invalidation الآمنة من بين الاحتمالين في التقرير؛ لا نضيف
دعم عمليات خلفية تحفظ إلى وجهات خرج منها المستخدم.
## Implementation
- **Session-Bound Import Destination**: Removed embedded cycle/year switch controls from `ImportCenterView.xaml` in favor of clear status indicator reflecting the top navigation bar SSOT session.
- **Atomic Pending Stage Invalidation**: Added `ImportStageStore.InvalidatePending()` to discard `Pending` stages when the active year, cycle, or user changes. In-flight (`Committing`) and completed stages are strictly preserved.
- **Pipeline Replay Prevention**: `AppSession.ContextChanged` invalidates pending stages through the composition root on login/year/cycle transitions. View-model disposal discards its pending previews. Stale tokens fail with `STAGE_EXPIRED` after switching away and back.
- **Late Preview Suppression**: Added cancellation token checks after async preview generation to discard stages registered after cancellation or disposal.
- **Verification**: `ImportStageTokenTests` (including `InvalidatePendingPreventsReplayAfterSwitchingAwayAndBack` and `InvalidatePendingPreservesClaimedInFlightCommits`), `ImportCenterViewModelTests`, and `ImportCenterBatchTests` verify stage lifecycle safety.
- **Parent regression review**: A context revision also prevents late asynchronous preview registration and retry of a cancelled/failed old-context claim. Both races failed dedicated tests before the fix. Claimed successful commits may finish, and same-context cancellation remains retryable.
