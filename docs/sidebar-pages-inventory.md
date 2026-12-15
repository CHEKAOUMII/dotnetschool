# Inventaire des pages de la barre latérale (Sidebar)

> Dernière vérification : 11 décembre 2026
> Périmètre : application desktop `Pencil2.App` en mode serveur PostgreSQL (`ServerPilot.Enabled = true`).

Ce document liste les catégories (groupes d'accordéon) et les sous-pages du sidebar, avec leur
état réel d'affichage : page enregistrée, rôle autorisé et page supportée par le serveur.

## 1. Sources de vérité

| Élément | Fichier |
|---|---|
| Structure du menu (ordre, icônes, page ids) | [`SidebarMenu.cs`](../dotnet/src/Pencil2.App/Shell/SidebarMenu.cs) |
| Construction / filtrage du sidebar | [`ShellViewModel.cs`](../dotnet/src/Pencil2.App/Shell/ShellViewModel.cs) (`RebuildSidebar`) |
| Libellés arabes | [`Strings.resx`](../dotnet/src/Pencil2.App/Resources/Strings.resx) (clés `Nav.*`) |
| Libellés français | [`Strings.fr.resx`](../dotnet/src/Pencil2.App/Resources/Strings.fr.resx) |
| Vues réellement livrées | [`PageRegistrations.cs`](../dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs) |
| Rôles autorisés par page | [`RoleCapabilities.cs`](../dotnet/src/Pencil2.Application/Auth/RoleCapabilities.cs) (`PageDefaults`) |
| Pages supportées en mode serveur | [`CalendarAndSettingsEndpoints.cs`](../dotnet/src/Pencil2.Server/Endpoints/CalendarAndSettingsEndpoints.cs) (`SupportedPages`) |

## 2. Pipeline d'affichage

Une page n'apparaît dans le sidebar que si **les trois conditions** sont réunies :

1. **Rôle** : le rôle courant figure dans `RoleCapabilities.PageDefaults[pageId]`
   (`admin` et `developer` contournent cette matrice).
2. **Vue livrée** : le `pageId` est enregistré dans `PageRegistrations.All`.
3. **Disponibilité** : `PilotModuleAvailability.IsPageAvailable(pageId)` renvoie `true`,
   c'est-à-dire page de base, ou page annoncée **et** présente dans `SupportedPages`
   du bootstrap serveur.

Les pages autorisées mais absentes de toute section atterrissent dans un groupe de secours
« صفحات أخرى » (`more`) — vide actuellement.

## 3. Structure complète

Légende :
- **✓** visible pour un directeur d'établissement (`principal`) en mode serveur.
- **✗ rôle** : la page existe mais le directeur n'a pas le droit (admin/developer seulement).
- **✗ vue** : aucune vue n'est enregistrée dans `PageRegistrations.All` → jamais affichée.
- **✗ serveur** : vue livrée mais absente des pages supportées par le serveur.

| Catégorie (ar) | Catégorie (fr) | Sous-page (ar) | page id | Directeur / serveur |
|---|---|---|---|---|
| الرئيسية | Accueil | لوحة القيادة | `index` | ✓ |
| تدبير التلاميذ | Gestion des élèves | لائحة التلاميذ | `students-list` | ✓ |
| | | حركة التلاميذ | `students-movement` | ✓ |
| | | التلاميذ الوافدون | `students-arrivals` | ✓ |
| | | التلاميذ المغادرون | `students-departures` | ✓ |
| | | «القين» السري للتلاميذ | `students-access-codes` | ✓ |
| | | الدعم المدرسي | `student-support` | ✗ vue |
| تدبير المراسلات | Gestion du courrier | طلب ملف مدرسي | `school-file-request` | ✓ |
| | | إرسال ملف مدرسي | `school-file-send` | ✓ |
| تدبير الحصص | Gestion des séances | استعمال الزمن | `timetable` | ✓ |
| | | إعادة توزيع الحصص | `timetable-redistribution` | ✓ |
| تدبير الغياب | Gestion des absences | الغياب اليومي | `absence-daily` | ✓ |
| | | ورقة الغياب الأسبوعية | `absence-weekly` | ✓ |
| | | غياب التلاميذ | `absence-students` | ✓ |
| | | مراسلة المتغيبين | `absence-correspondence` | ✓ |
| | | تحليل الغياب | `absence-analytics` | ✓ |
| تدبير الامتحانات | Gestion des examens | جدولة الامتحانات | `exams-schedule` | ✗ rôle |
| | | قاعات الامتحان | `exams-rooms` | ✗ rôle |
| | | حراسة الامتحانات | `exams-proctors` | ✗ rôle |
| | | الروائز | `exams-tests` | ✗ vue |
| | | أوراق الامتحان | `exam-papers` | ✗ vue |
| تدبير النتائج | Gestion des résultats | مسك النقط | `grades-sheets` | ✓ |
| | | أوراق التنقيط الدورية | `periodic-grade-sheets` | ✓ |
| | | تتبع أوراق التحرير | `exam-paper-tracking` | ✓ |
| | | معدلات المراقبة المستمرة | `grades-results` | ✓ |
| | | نقاط المراقبة المستمرة | `grades-continuous-assessment-marks` | ✓ |
| | | قرار مجلس القسم | `class-council` | ✓ |
| | | قرار التوجيه | `students-orientation` | ✓ |
| | | مركز النتائج | `results-hub` | ✗ vue |
| تدبير الموظفين | Gestion du personnel | قائمة الأساتذة | `teachers-list` | ✓ |
| | | المفتشون | `inspectors` | ✓ |
| | | متابعة الأداء | `tracking-teachers-performance` | ✓ |
| | | الحضور والغياب | `staff-attendance` | ✓ |
| | | التقرير اليومي | `staff-daily-report` | ✓ |
| | | الحصص التعويضية | `compensation-tracking` | ✓ |
| | | شواهد العمل | `staff-work-certificates` | ✓ |
| | | المحاضر | `staff-minutes` | ✓ |
| التقارير والإحصائيات | Rapports et statistiques | الإحصائيات | `analytics` | ✗ vue |
| | | الاستمارات الإدارية | `reports-forms` | ✗ serveur |
| | | الشواهد المدرسية | `reports-certificates` | ✗ vue |
| | | مردودية الأساتذة | `teachers-performance` | ✗ vue |
| | | تقارير الأسدس | `reports-semester` | ✗ vue |
| الإعدادات والإدارة | Paramètres et administration | إعدادات المؤسسة | `settings-school` | ✓ |
| | | مركز الاستيراد | `settings-imports` | ✓ |
| | | المعطيات المرجعية | `settings-defaults` | ✓ |
| | | المستخدمون | `settings-users` | ✗ rôle |
| | | المزامنة | `settings-sync` | ✗ vue |
| | | الترخيص | `settings-license` | ✗ vue |
| | | السجلات | `settings-logs` | ✗ vue |
| | | إدارة التطبيق | `app-admin` | ✗ vue |

**Total visible pour un directeur en mode serveur : 33 pages**, réparties sur 8 catégories.
Le groupe « تدبير الامتحانات » et le groupe « التقارير والإحصائيات » n'apparaissent pas du tout,
car aucune de leurs pages ne remplit les conditions ci-dessus.

## 4. Correspondance avec la capture d'écran

La capture montre le groupe « تدبير النتائج » déplié avec 7 sous-pages :

```
مسك النقط
أوراق التنقيط الدورية
تتبع أوراق التحرير
معدلات المراقبة المستمرة
نقاط المراقبة المستمرة
قرار مجلس القسم
قرار التوجيه
```

Cette liste correspond exactement à `SidebarMenu.Sections["results"]` privé de `results-hub`
(qui n'a pas de vue). L'ordre des groupes à l'écran (Accueil, élèves, courrier, séances,
absences, résultats, personnel, paramètres) correspond à l'ordre du code une fois
`exams` et `reports` retirés par les filtres.

## 5. Pages déclarées sans vue

Ces `pageId` sont référencés dans `SidebarMenu` mais n'ont **aucune entrée** dans
`PageRegistrations.All` : ils ne s'afficheront pour aucun rôle, même admin.

- `student-support` — الدعم المدرسي
- `results-hub` — مركز النتائج
- `exams-tests` — الروائز
- `exam-papers` — أوراق الامتحان
- `analytics` — الإحصائيات
- `reports-certificates` — الشواهد المدرسية
- `teachers-performance` — مردودية الأساتذة
- `reports-semester` — تقارير الأسدس
- `settings-sync` — المزامنة
- `settings-license` — الترخيص
- `settings-logs` — السجلات
- `app-admin` — إدارة التطبيق

## 6. Pages supportées par le serveur (`SupportedPages`)

Liste retournée dans `SettingsBootstrapResponse` et utilisée par
`PilotModuleAvailability` :

```
settings-school
grades-continuous-assessment-marks
periodic-grade-sheets
grades-results
exam-paper-tracking
settings-defaults
absence-weekly
absence-students
students-arrivals
students-departures
school-file-request
school-file-send
inspectors
settings-users
students-access-codes
settings-imports
timetable-redistribution
students-register
students-movement
students-status
students-files
compensation-tracking
staff-daily-report
staff-work-certificates
staff-minutes
tracking-teachers-performance
```

Les pages de base (`BaselinePages`), toujours disponibles :
`index`, `students-list`, `student-profile-prototype`, `students-roster-preview`,
`absence-daily`, `absence-analytics`, `timetable`, `timetable-teachers`, `timetable-students`,
`students-orientation`, `teachers-list`, `staff-attendance`, `class-council`,
`absence-correspondence`, `grades-sheets`.

`timetable-teachers` et `timetable-students` sont des alias de `timetable` : ce ne sont pas
des entrées du sidebar, seulement des routes de navigation.

## 7. Comment rendre une page visible

1. Créer le `ViewModel` + la `View` WPF.
2. Enregistrer la paire dans `PageRegistrations.All` (`dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs`).
3. Vérifier / ajuster les rôles dans `RoleCapabilities.PageDefaults`
   (`dotnet/src/Pencil2.Application/Auth/RoleCapabilities.cs`).
4. Pour le mode PostgreSQL, ajouter le `pageId` à `SupportedPages` dans
   `dotnet/src/Pencil2.Server/Endpoints/CalendarAndSettingsEndpoints.cs`,
   puis **redéployer `Pencil2.Server`** (les changements backend ne prennent effet
   qu'après rebuild/redéploiement du serveur).
5. Rebuilder `dotnet/src/Pencil2.App/Pencil2.App.csproj` pour que le raccourci Desktop
   utilise la nouvelle version.

## 8. Anomalies de libellé repérées

- `students-access-codes` : « القين السري للتلاميذ » → probablement « الرقم السري للتلاميذ »
  (`Strings.resx`, clé `Nav.students-access-codes`).
- `results-hub` existe dans les libellés et le menu, mais la page n'est pas livrée :
  à implémenter ou à retirer de `SidebarMenu.Sections`.
