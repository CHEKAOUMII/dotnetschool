# إعداد الدخول إلى لوحة مراقبة نبراس

تعمل اللوحة بهوية تقنية واحدة يضبطها مشغّل الخادم خارج قاعدة بيانات المؤسسة. تُفتح صفحة الدخول عبر `/monitor/login` على اتصال HTTPS. يتطلب الدخول اسم الهوية التقنية وكلمة مرورها ورمزًا من تطبيق المصادقة. تبقى اللوحة مغلقة ما لم تُفعّل الهوية ويكتمل إعدادها.

## الربط الأول على جهاز Windows موثوق

تظهر صورة QR في نافذة محلية خاصة وقت الإعداد فقط. صفحة الدخول العامة تطلب الرمز المتغيّر من تطبيق المصادقة. إذا كان الهاتف مرتبطًا بالفعل، استخدم إدخال Nibras في التطبيق. لا تبدأ ربطًا جديدًا للحصول على رمز دخول.

1. على جهاز فيه Python مع Tkinter و`opencv-python` و`pywin32`، شغّل من جذر المشروع `pythonw -I -B deploy/postgresql/scripts/monitor_enroll.py` بعيدًا عن مشاركة الشاشة.
2. اختر اسمًا تقنيًا وكلمة مرور مخصّصة من 20 إلى 256 حرفًا. اضغط «عرض رمز الربط QR» وامسح الصورة بتطبيق المصادقة. أدخل الأرقام الستة في النافذة واضغط «تأكيد الربط وحفظ الإعداد محليًا» خلال خمس دقائق. إذا أغلقت النافذة قبل التأكيد، فتجاهل إدخال التطبيق غير المؤكَّد عند إعادة المحاولة.
3. تحفظ الأداة الإعداد المؤكَّد محليًا بتشفير Windows DPAPI لحساب المستخدم في `%LOCALAPPDATA%\Nibras\monitoring.pending.dpapi`. يضم الإعداد اسم الهوية وقيمة التحقق من كلمة المرور ومفتاح المصادقة وعَلَم التفعيل. تبقى كلمة المرور الأصلية خارج الملف. لا تشارك الملف أو صورة QR أو الرمز.
4. الأداة تعمل دون اتصال. بعد التأكيد، يتطلب التفعيل نقل الإعداد عبر قناة إدارة محمية إلى ملف خاص بصلاحية `0600` خارج المستودع، وربطه عبر `env_file` بخدمة `pencil2-server` وحدها وإعادة إنشاء حاويتها. تجنّب طباعة القيم في الطرفية أو السجلات. تحقّق من الجاهزية وحماية المسارات قبل أرشفة الملف المشفّر محليًا. أي ربط جديد يحتاج إلى تنسيق استبدال المفتاح على الخادم.

## تجهيز الهوية في بيئة اختبار معزولة

1. احفظ كلمة مرور طويلة وعشوائية ومخصّصة للوحة في مدير كلمات المرور. اختر اسمًا خاصًا بالهوية التقنية، بطول لا يتجاوز 128 حرفًا ومن دون مسافات في بدايته أو نهايته.
2. نفّذ المقطع التالي على جهاز Linux موثوق داخل مجلد خاص خارج المستودع. تُقرأ كلمة المرور بإدخال مخفي. يُنشأ الملف بصلاحية `0600` ويفشل الأمر إذا كان الملف موجودًا مسبقًا.

   ```bash
   python3 - <<'PY'
   import base64
   import getpass
   import hashlib
   import os
   import re
   import secrets

   with open("/dev/tty", encoding="utf-8") as tty:
       print("Monitoring username: ", end="", flush=True)
       username = tty.readline().strip()
   if not re.fullmatch(r"[A-Za-z0-9_.@-]{1,128}", username):
       raise SystemExit("Use 1–128 letters, digits, or characters from _.@-")
   password = getpass.getpass("Monitoring password: ")
   if not 20 <= len(password) <= 256:
       raise SystemExit("Use a generated password of 20–256 characters")
   if password != getpass.getpass("Confirm password: "):
       raise SystemExit("Passwords differ")

   salt = secrets.token_bytes(16)
   digest = hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), salt, 600_000, dklen=32)
   verifier = ".".join(base64.b64encode(part).decode("ascii") for part in (salt, digest))
   seed = base64.b32encode(secrets.token_bytes(20)).decode("ascii")
   fd = os.open("monitoring-auth.env", os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
   with os.fdopen(fd, "w", encoding="ascii") as f:
       f.write(
           f"MonitoringAuth__Enabled=true\n"
           f"MonitoringAuth__Username={username}\n"
           f"MonitoringAuth__PasswordHash={verifier}\n"
           f"MonitoringAuth__TotpSecret={seed}\n"
       )
   PY
   ```

3. انقل قيمة `MonitoringAuth__TotpSecret` مباشرة من الملف الخاص إلى تطبيق المصادقة باستخدام الإدخال اليدوي. اختر TOTP بـ SHA-1 وستة أرقام وفترة 30 ثانية. تأكّد من ضبط الساعة تلقائيًا على الهاتف والخادم. احفظ الملف والنسخة الاحتياطية منه في مكان محمي. أبقِ كلمة المرور وبذرة TOTP وقيمة التحقق خارج المستودع وسجلّات التشغيل والمحادثات. [مواصفات TOTP](https://www.rfc-editor.org/rfc/rfc6238.html) · [دليل OWASP لتخزين كلمات المرور](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html)
4. مرّر الملف إلى بيئة عملية `Pencil2.Server` وحدها عبر آلية الأسرار المعتمدة. في Docker Compose يمكن إضافة `env_file` إلى خدمة `pencil2-server` في ملف تجاوز يديره المشغّل خارج المستودع، مع مسار مطلق للملف الخاص. تأكّد من وصول الإعدادات إلى الحاوية، وتجنّب طباعة إعدادات البيئة أو إعداد Compose الناتج. عند إنهاء HTTPS في الوكيل العكسي، اضبط شبكة الوكيل الموثوق بحيث يرى التطبيق الطلب على أنه HTTPS.

## التحقق وسحب الوصول

- اختبر باستخدام بيانات اصطناعية على بيئة معزولة. افتح `/monitor/` و`/monitor/dashboard.js` و`/monitor/snapshot` و`/monitor/export` قبل الدخول. يجب أن تعيد المسارات `401` حتى عند إرفاق رمز جلسة Directeur. جرّب كلمة مرور أو رمز TOTP خاطئًا وتحقّق من رفض الدخول.
- أدخل العوامل الصحيحة من `/monitor/login` وتحقّق من فتح اللوحة. تنتهي الجلسة بعد 15 دقيقة من إنشائها. يسحب الخروج الجلسة فورًا. يرفض الخادم إعادة استخدام رمز TOTP الذي سبق أن قبله منذ بدء العملية.
- يُسمح بخمس محاولات تحقق لكل عملية خادم خلال أي دقيقة. بعد بلوغ الحد يعيد الخادم `429` ويذكر مدة الانتظار بالثواني في `Retry-After`. الحد مشترك بين أسماء المستخدمين وعناوين الاتصال. تحفظ العملية جلسة مراقبة واحدة، ويستبدل الدخول الناجح الجلسة السابقة.
- لسحب الوصول، اضبط `MonitoringAuth__Enabled=false`. لتبديل الاعتماد، أنشئ كلمة مرور وبذرة جديدتين وأعد تسجيل تطبيق المصادقة. يسحب التطبيق الجلسة القائمة عند تحميل تغيير في إعدادات الهوية. عند استخدام متغيرات البيئة، أعد إنشاء الحاوية لتمرير القيم الجديدة. إعادة تشغيل العملية تسحب الجلسة وتصفّر عدّاد المحاولات وحالة استخدام رموز TOTP.
- صُمّمت الجلسة وحد المحاولات ومنع تكرار TOTP لخادم بعملية واحدة. يتطلب تشغيل نسخ متعددة تنسيق هذه الحالات بينها قبل إتاحة الدخول.

يشغّل الأمر التالي اختبارات المصادقة المعزولة من جذر المستودع.

```powershell
dotnet test dotnet/tests/Pencil2.Server.Tests/Pencil2.Server.Tests.csproj --filter FullyQualifiedName~MonitoringAuth
```
