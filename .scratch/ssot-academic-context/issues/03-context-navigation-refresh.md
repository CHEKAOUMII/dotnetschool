# 03 — إعادة تفعيل الصفحة عند تغيير سياق الجلسة

Status: ready-for-agent
Type: task
Blocked by: 02

## التنفيذ

- أصلح التعارض بين `RefreshCurrentPageAsync` واختصار same-page
  `INavigationTarget` في `NavigationService`.
- ميّز تحديث السياق الصريح عن تغيير تبويب/معامل داخل الصفحة. تأكد من تفعيل
  السنة والسلك الجديدين وإلغاء التحميل السابق وفق نمط المشروع.
- احفظ هوية التلميذ وطلب التنقل وتبويب استعمال الزمن، واحفظ المشاركة في
  workspace عند تنقل داخلي عادي. لا تُظهر مطالبتَي حفظ للتبديل نفسه.
- أزل/عدّل الاشتراكات الزائدة فقط إذا لزم ذلك لمنع تحميل متعارض أثبته المسار.

## القبول

- اختبار يستخدم `NavigationService` الحقيقي يثبت إعادة تحميل سياق ملف
  التلميذ واستعمال الزمن بعد تغيير الشريط، لا مجرد حفظ parameter في fake.
- البقاء/فشل الحفظ لا يغيران الجلسة؛ التنقل بين تبويبات الجدول لا يفقد المسودة.

## Comments

المطلوب إصلاح دورة التفعيل، لا إعادة بناء نظام التنقل أو تخزين مسودات متعددة.

## Implementation

- **Explicit Destination Refresh**: `INavigationService.RefreshAsync` and `NavigationService.NavigateCoreAsync(..., forceRecreate: true)` resolve the same-page shortcut issue. The active view-model is recreated from its factory with the new session context while preserving navigation parameters (`INavigationTarget.NavigationParameter`).
- **Internal Tab Navigation Preserved**: Ordinary tab navigation (e.g. Timetable modules) uses `NavigateAsync` with `forceRecreate: false`, sharing the existing instance and preserving dirty drafts without prompt.
- **Single Prompt Guard**: `ShellViewModel.SwitchDestinationAsync` queries `NavigationService.CanLeaveAsync` exactly once. If confirmed, `RefreshAsync` bypasses `CanLeaveAsync`, preventing duplicate save prompts.
- **Verification**: `NavigationContextRefreshTests` tests parameter preservation, instance recreation, and dirty cancellation with real `NavigationService`.
