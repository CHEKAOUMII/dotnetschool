# فهرس الباتشات المقترحة — الموجة 11، المسار 1

**كل الباتشات هنا مسودات مراجعة في مجلد الوكيل فقط. لم يُطبَّق أيٌّ منها على الشجرة المشتركة، ولم يُبنَ المشروع.** يدمجها المنسّق وحده بعد تسليم الموجة 10 ومراجعة كل باتش على شجرته النهائية (قد تنزاح أرقام الأسطر؛ سياقات الباتشات ملتقطة من الشجرة أثناء عمل الموجة 10، فراجع كل هانك قبل التطبيق).

## ترتيب الدمج المقترح والاعتماديات

| الترتيب | الباتش | يعتمد على | ملفاته |
|---|---|---|---|
| 1 | `01-vm-unavailable-expiry-year.patch` | — | `Startup/FirstSetupWizardViewModel.cs` |
| 1 (معاً) | `01b-gateway-unavailable.patch` | 01 (نفس الحزمة؛ النوع الجديد يُستعمَل في 01) | `Services/Pilot/PilotFirstSetupGateway.cs` |
| 2 | `04-resources-ar-fr.patch` | — (يمكن قبلهما منطقياً، ويُفضّل معهما) | `Resources/Strings.resx`، `Resources/Strings.fr.resx` |
| 3 | `02-wizard-window-ux.patch` | 01 (`BusyLabel`/`PreviewExpiresLabel`) | `Startup/FirstSetupWizardWindow.xaml/.cs` |
| 3 (معاً) | `03-login-window-ux.patch` | 04 (`Pilot.ChangePasswordHeading`، `Pilot.FirstSetup.Open` فرنسياً) | `Startup/LoginWindow.xaml/.cs`، `Startup/LoginViewModel.cs` |
| 3 (معاً) | `tests-draft/Wave11DesktopUxReviewTests.cs` ← `dotnet/tests/Pencil2.App.Tests/Pilot/` | 01+01b+02+03+04 | اختبار جديد فقط |

**فحص جاف منفَّذ فعلاً أثناء المراجعة:** `git apply --check` لكل باتش منفرداً على الشجرة الحالية نجح بخروج 0 (01، 01b، 02، 03، 04) بعد تصحيح عدّادات الهانك وسياقاتها (أدوات الإصلاح محفوظة في `tools/` تحت هذا المجلد). هذا فحص نصي فقط ضد الشجرة أثناء عمل الموجة 10 — لا يثبت تجميعاً ولا اختبارات، ولا يغني عن مراجعة كل هانك على الشجرة النهائية المستقرة.

## فحوص المنسق بعد الدمج (لم تُشغَّل هنا)

1. بناء `Pencil2.App.csproj` القانوني (0/0) — الالتزام الدائم في `AGENTS.md`.
2. مرشّح الموارد أولاً: `LocalizationParityTests` — دليل إغلاق P0-2.
3. مرشّح المعالج: `ActivationWizardTests|Wave9WizardBindingTests|FirstSetupProgressHttpStoreTests|Wave11DesktopUxReviewTests` — خصوصاً أن `InvalidPreviewIsUniformWithoutPinOrAccount` وتأكيدات 401/404/410/403 في البوابة **لم تتغير**.
4. سيناريوهات يدوية `S-first-open`…`S-cluster` في `../سيناريوهات-قبول.ar.md` على مختبر اصطناعي، مع لقطات عند تكبير 150% وارتفاع عمل قصير.
5. **تنبيه خادم:** هذه الباتشات لا تمس `Pencil2.Server`؛ يبقى تنبيه إعادة بناء/نشر الخادم قائماً على تغييرات الموجة 10 المتوازية نفسها

## ما ليس في الباتشات عمداً

- P0-4 (كتم/تحييد خطأ غياب التقدم عند الفتح الأول): قرار مالك + سيناريو، انظر التقرير.
- P1-2 (مدخل استئناف من الإعدادات داخل الشل): ربط أكبر من نافذة ما قبل الدخول.
- P2-4 (نقل النصوص الصلبة في XAML إلى الموارد): قرار منتج لغوي (ar فقط أم ar/fr).
- P2-2 (افتراضي «تذكّرني») وP2-6 (مطالبة إغلاق) وP2-7 (قالب طول كلمة المرور): قرارات تجربة بشرية.
