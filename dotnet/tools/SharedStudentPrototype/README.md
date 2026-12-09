# تجربة ملف تلميذ مشترك

هل يرى المدير، من جلسة أخرى في Pencil2، التعديل الذي حفظه المختص الاجتماعي؟ تستخدم التجربة سجلاً وهمياً واحداً في قاعدة `school_app_prototype` على `hermes`.

## فتح النافذتين

الخدمة على الخادم تستمع على `127.0.0.1:9081`. على كل جهاز Windows مشارك، افتح نفق SSH إلى `hermes` باستخدام مفتاح ذلك الجهاز. في PuTTY، أضف تحويلاً من نوع **Local** من `19091` إلى `127.0.0.1:9081` واترك الجلسة مفتوحة. النفق مُشغّل على حاسوب التطوير أثناء التسليم.

من جذر المشروع على Windows، ابنِ نسخة Debug في مجلد منفصل ثم افتح دوراً على كل جهاز، أو افتح النافذتين على جهاز واحد.

```powershell
$prototypeOutput = Join-Path $env:TEMP 'Pencil2-SharedStudentPrototype'
dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj -c Debug -o $prototypeOutput
$prototypeExe = Join-Path $prototypeOutput 'Pencil2.App.exe'
Start-Process $prototypeExe -ArgumentList '--shared-student-prototype', 'editor'
Start-Process $prototypeExe -ArgumentList '--shared-student-prototype', 'director'
```

1. في نافذة المختص، غيّر حالة المتابعة واضغط **حفظ التعديل**.
2. في نافذة المدير، اضغط **تحديث العرض**. تظهر الحالة الجديدة ورقم النسخة.
3. لتجربة التعارض، افتح نافذتي مختص على النسخة نفسها. احفظ من الأولى وحاول الحفظ من الثانية. يطلب التطبيق تحديث العرض قبل إعادة المحاولة.

دور المدير للعرض فقط في واجهة النموذج. التحكم الفعلي في الصلاحيات عمل مستقل قبل استخدام بيانات التلاميذ الحقيقية. تشغيل Pencil2 المعتاد يفتح مسار SQLite المشفّر.

## إعادة نشر الخدمة

انسخ `server.py` و`install.sh` إلى المجلد نفسه على Ubuntu وشغّل `bash install.sh` كمستخدم يملك `sudo`. ينشئ المثبّت قاعدة التجربة وحسابها ويشغّل خدمة المستخدم `pencil2-shared-student-prototype.service`. يمكن إيقافها باستخدام `systemctl --user stop pencil2-shared-student-prototype.service`.
