# عقود التكامل المحلية

- يعلن رد الدخول دعم القياس عبر `officeTelemetryEnabled`. يجمع العميل عينات الجلسة ويرسل `OfficeReport` إلى `POST /api/v1/office-telemetry`. يحتوي الطلب `installation` عشوائيًا و`samples` حتى 100 عنصر. يتضمن كل عنصر `screen` و`metric` و`durationMs` وفق [العقد المشترك](../../dotnet/src/Pencil2.Contracts/OfficeTelemetry.cs). يعيد الخادم 204 للتقرير المقبول، و400 للشكل المرفوض، و413 عند تجاوز 12 KiB.
- GET /monitor/offices يعيد OfficeSummary بالصيغة التالية، بأسماء خصائص C# العادية وcamelCase في JSON. إذا لم تصل تقارير حديثة تكون activeOffices وactiveSessions مجهولتين. يبقى عدد الاتصالات في performance.officeConnections. القيم الزمنية بالميلي ثانية وقد تغيب عند غياب العينة.

~~~json
{"measuredAtUtc":"2026-12-13T15:00:00Z","activeOffices":2,"activeSessions":3,"peakOffices":3,"rejectedVersions":1,"versions":[{"version":"1.0.0","count":2}],"reconnections":2,"screens":[{"screen":"DailyAbsences","confirmed":3,"unconfirmed":1,"conflicts":0,"failed":0,"saveP95Ms":200,"changes":3,"syncP95Ms":500,"editingP95Ms":null}]}
~~~

- ينتج المراقب المستقل `external-incidents.json` عند التشغيل الفعلي فقط. يقرأ `GET /monitor/incidents` هذا الملف ويضيف `stale` بعد مقارنة وقت القياس بساعة الخادم. يعيد `null` عند الغياب أو الرفض. الحد 256 KiB و200 حادثة. تُكتب التواريخ في الملف بتوقيت UTC مع الحرف Z. يعرض `completed` عدد الفحوص المنجزة خلال 24 ساعة، و`expected` التقدير بحسب المؤقت. يحصي `longestGapSeconds` أطول فاصل بالثواني. يقبل الحقلان الأخيران `null` عند غياب التغطية. يشير `truncated` إلى اقتطاع السجل.

~~~json
{"schema":1,"measuredAtUtc":"2026-12-13T15:00:00Z","completed":280,"expected":288,"longestGapSeconds":900,"coverageAvailable":true,"truncated":false,"incidents":[{"incident":"service","stage":"healthz,readyz","reason":"unreachable","severity":"failure","openedAtUtc":"2026-12-13T14:00:00Z","lastSeenAtUtc":"2026-12-13T14:05:00Z","recoveredAtUtc":null,"ackedAtUtc":null,"delivery":"accepted","attempts":1,"lastAttemptAtUtc":"2026-12-13T14:00:00Z","notice":"failure"}]}
~~~

- incident من KNOWN_INCIDENTS، وstage وreason من evaluate.py وprobe.py، severity من failure/warning. delivery من pending/accepted/failed/unknown، وnotice من failure/repeat/recovery. attempts مجموع المحاولات للوقوع. recoveredAtUtc وackedAtUtc وlastAttemptAtUtc تقبل null. وقت التعافي هو أول تحقق سليم ولو فشل إرسال التعافي.
