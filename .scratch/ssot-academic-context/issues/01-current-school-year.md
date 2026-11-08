# 01 — توحيد قاعدة السنة الدراسية الحالية

Status: ready-for-agent
Type: task
Blocked by: none

## التنفيذ

- اقرأ [المواصفة](../spec.md). أضف أو وسّع مدخلًا بسيطًا في Domain يحسب السنة
  من `DateOnly` وفق 1 أغسطس؛ استخدمه بدل حساب سبتمبر المكرر.
- اربط `AppSession` وملء خيارات السنوات وتهيئة الجلسة بهذه القاعدة عبر
  `TimeProvider`، وراجع مستهلكي تحديد السنة الحالية الآخرين.
- حدّث `SchoolYearCalendar.CreateDefault` إلى 1 أغسطس–31 يوليو. احفظ تواريخ
  التقويم المخزنة والمخصصة وحالات القفل وإعادة الفتح دون ترحيل بيانات واسع.
- اجعل مزامنة قواعد التنقيط في `StartupCoordinator` تتعرف على السنة الحالية
  من القاعدة نفسها؛ سنة التصفّح السابقة تستعمل `CreateOnly` مع حماية القواعد.

## القبول

- حدود يوليو/أغسطس وأغسطس/سبتمبر صحيحة، مع اختبار تاريخ محلي مضبوط.
- لا تبقى قاعدة إنتاجية مكررة تختار سبتمبر للسنة الحالية.
- يبيّن اختبار السلوك أن سنة تاريخية لا تتحول إلى سنة مزامنة بسبب اختيارها.

## Comments

أوصاف سبتمبر والـsaved-default في الخطط السابقة مستبدلة بقرار المالك الأخير.

## Implementation

- **Domain Academic Boundary**: `SchoolYearCalendar.FromDate` and `FromTimeProvider` implement August 1 – July 31 inclusive using `TimeProvider.GetLocalNow()`.
- **Default Calendar**: `SchoolYearCalendar.CreateDefault` generates 1 August – 31 July. Stored custom calendar dates and closed/reopen permissions are preserved without database migration.
- **Startup Rule Provisioning**: `StartupCoordinator.ResolveProvisionModeAsync` evaluates against calendar date (`SchoolYearCalendar.FromTimeProvider`), applying `CreateOrSync` to the current academic year and `CreateOnly` to historical years. XML doc comment updated.
- **Verification**: `SchoolYearStateEvaluatorTests` and `AppSessionTests` verify date boundaries and rule provisioning mode safety.
- **Parent regression review**: Corrected offset handling in `FromDateTime` to preserve the supplied local calendar date. Two opposite-offset boundary cases and a custom `TimeProvider.LocalTimeZone` case failed before the fix and pass in the parent Domain gate.
- **Final source sweep**: Removed the separate September calculation in the legacy `SchoolYearCalendarSnapshot` fallback. It now calls the Domain helper. July/August fallback tests pass in the 1,650-case Application gate.
