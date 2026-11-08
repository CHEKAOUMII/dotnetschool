# Attadbir — Lookup Reference

Source: `AttadbirDbProf.mdb` (personnel/reference database), dumped 2026-10-11 via ACE OLEDB.
No saved queries/views exist in this file — all lookups are physical `R_*` tables.

> Coverage: this is the ONLY database in the workspace that could be opened.
> `AttadbirDb00-00.mdb`, `AttadbirDb26-27.mdb` (+ dated copies), and both copies of
> `AttadbirDbParam.mdb` are password-protected ("Not a valid password") and their
> lookups are NOT included here. Re-run the dump once passwords are available.

## Conventions

- `CD_*` = code (join key), `LL_*` = French label, `LA_*`/`la_*` = Arabic label.
- `NULL` = database NULL. An empty cell = empty string (different from NULL).
- Decimal values use a comma (`30244966,0000`) — French locale formatting; the integer part is the effective key.
- All columns are nullable; only the three Yes/No columns (marked `NOT NULL`) are required.
- All Text columns are `Text(255)` regardless of content; codes are stored as text unless typed `Long`.
- No PK/FK metadata is visible through OLEDB for these tables, so joins below are inferred from column names + types, not enforced constraints.

## Index

| Lookup | Rows | Key column | Content |
|---|---|---|---|
| R_CADRE | 115 | CD_CADRE (Text) | Staff cadres/grades families (FR + AR) |
| R_CentreForm | 59 | — (label only) | Training centres (CFI/CPR/ENS/ENSET…) |
| R_CYCLE | 12 | CD_CYCLE (Text) | Education cycles (préscolaire → qualifiant, CPGE/BTS, formation) |
| R_DipProf | 22 | CD_DIPP (Text) | Professional diplomas |
| R_DipSCol | 25 | CD_DIPS (Text) | Academic diplomas |
| R_Discip | 54 | CD_Discip (Text) | Teaching subjects/disciplines |
| R_DIVISION | 15 | CD_DIVISION (Long) | Divisions (placeholder labels!) |
| R_ENTADM | 0 | CD_ENTADM (Long) | Admin entities — EMPTY, codes referenced by R_DIVISION (1–6) |
| R_FILIERE | 12 | CD_FILIERE (Text) | Streams/tracks (général, technique, sciences…) |
| R_FONCT | 138 | CD_Fonc (Text) | Job functions/posts + category flag |
| R_GRADE | 322 | CD_GRADE (Text) | Grades, linked to cadre/corps/category + échelle |
| R_MOD_ACCES_GRADE | 10 | MODAVGRA (Text) | Grade access modes (concours, choix, examen…) |
| R_MODEAFFE | 20 | CD_MODAFFE (Text) | Assignment modes (recrutement, mouvement, reprise…) |
| R_NATION | 54 | CD_NATION (Text) | Nationalities (note: `LA_NATION` holds Latin country codes, not Arabic) |
| R_NIVEAUENS | 41 | CD_NIVENS (Text) | Education levels per cycle |
| R_Position | 32 | CD_Position (Text) | Administrative positions (activité, congé, détachement…) |
| R_SERVICE | 8 | CD_SERVICE (Long) | Services (placeholder labels!) |
| R_SitFam | 4 | Sit_Fam (Text) | Family status (C/D/M/V) |
| R_Statut | 9 | CD_Statut (Text) | Employment status (titulaire, stagiaire…) |
| R_TABSERV | 54 | CD_TSERVICE (Decimal) | Service-load table: hours/classes per discipline × filière × niveau (sample data) |
| R_TABSERV_INSP | 0 | CD_TABSERVINS (Decimal) | Inspector service-load — EMPTY (columns only) |
| R_TYPEENS | 0 | CD_TYPEENS (Text) | Education types — EMPTY, referenced (as NULL) by R_TABSERV |
| ACTIVITE | 0 | — | Main table: staff assignments (empty template) |
| DATAIDENTIFPERSONNEL | 0 | — | Main table: staff identity (empty template) |

## Join / usage map (for reuse)

Main tables → lookups:

- `DATAIDENTIFPERSONNEL.CD_GRADE` → `R_GRADE.CD_GRADE`
- `DATAIDENTIFPERSONNEL.CD_CADRE` → `R_CADRE.CD_CADRE`
- `DATAIDENTIFPERSONNEL.CD_DISCIP` → `R_Discip.CD_Discip`
- `DATAIDENTIFPERSONNEL.CD_DIPS` → `R_DipSCol.CD_DIPS`
- `DATAIDENTIFPERSONNEL.CD_DIPP` → `R_DipProf.CD_DIPP`
- `DATAIDENTIFPERSONNEL.CD_NATION` → `R_NATION.CD_NATION`
- `DATAIDENTIFPERSONNEL.CD_POSITION` → `R_Position.CD_Position`
- `DATAIDENTIFPERSONNEL.CD_STATUT` → `R_Statut.CD_Statut`
- `DATAIDENTIFPERSONNEL.MODAVGRA` → `R_MOD_ACCES_GRADE.MODAVGRA`
- `DATAIDENTIFPERSONNEL.SIT_FAM` → `R_SitFam.Sit_Fam`
- `DATAIDENTIFPERSONNEL.VILLEFORM` (Text) → probably `R_CentreForm.NOM_ETABL` by label text (no code column exists)
- `ACTIVITE.CD_FONC` → `R_FONCT.CD_Fonc`
- `ACTIVITE.CD_MODAFFE` → `R_MODEAFFE.CD_MODAFFE`
- `ACTIVITE.CD_CYCLE` → `R_CYCLE.CD_CYCLE`
- `ACTIVITE.CD_SERVICE` → `R_SERVICE.CD_SERVICE` → `R_DIVISION.CD_DIVISION` → `R_ENTADM.CD_ENTADM` (chain; last link empty)
- `ACTIVITE.CD_ACTIVITES` (Decimal) → probably `R_TABSERV.CD_ACTIVITES` (unconfirmed)

Lookup → lookup:

- `R_NIVEAUENS.CD_CYCLE` → `R_CYCLE.CD_CYCLE`
- `R_GRADE.CD_CADRE` → `R_CADRE.CD_CADRE`; `CD_CORPS`/`CD_CATEG` group grades but have no dedicated tables (observed `CD_CATEG`: 10, 11, 13, 98, 99)
- `R_TABSERV.CD_DISCIP` → `R_Discip`, `.CD_FILIERE` → `R_FILIERE`, `.CD_NIVENS` → `R_NIVEAUENS`, `.CD_TYPEENS` → `R_TYPEENS` (all NULL — target empty)
- `R_SERVICE.CD_DIVISION` → `R_DIVISION`; `R_DIVISION.CD_ENTADM` → `R_ENTADM` (empty)

## Reuse notes / data-quality warnings

1. **Empty lookups**: `R_ENTADM`, `R_TYPEENS`, `R_TABSERV_INSP` have columns but zero rows. Do not seed FK constraints against them until populated.
2. **Placeholder labels**: `R_DIVISION` (`Division11`…) and `R_SERVICE` (`Service11`…) look like template test data, not real values.
3. **`R_CentreForm` has no code column** — joins must use the raw `NOM_ETABL` text; add a surrogate code when reusing.
4. **`R_NATION.LA_NATION` is misnamed**: it holds Latin uppercase country codes (`MAROC`, `FRANCE`), not Arabic.
5. **Always-NULL columns** (safe to drop or repurpose): `R_Discip.Type`, `R_GRADE.Flag`, `R_NIVEAUENS.LC_NIVENS`, `R_NIVEAUENS.cycle`, `R_TABSERV.CD_TYPEENS`.
6. **`R_FONCT.Flag` observed values**: `A`, `AP`, `E`, `EN`, `I`, `S`, blank (blank only on `9999`, `S000`, `M005`). Meaning undocumented — likely staff-category grouping; confirm before reusing as a discriminator.
7. **`R_CYCLE.flag`**: NULL except `5D=1, 5A=2, 5B=3, 5C=4, 5E=5` (display order for formation cycles, presumably).
8. **`R_GRADE.ECHELLE`**: NULL or one of `0, 5, 6, 7, 8, 9, 10, 11` (verified distinct values; `0` appears on `*99`/CBR legacy rows — treat as "n/a", not échelle 0).
9. **`R_CADRE` blank-label rows**: `100099`, `100101`–`100103`, `100301`–`100303`, `110599`, `990099`, `991401`, `991501`, `991601`, `991701`–`991706`, `999900` have empty/NULL labels — code shells only.
10. **`R_TABSERV` is sample workload data** (all rows: filière `1`, niveaux `2A1/2A2/2A3`), not a closed value list; `NEFSTAT10` codes (e.g. `2A31101110`) encode discipline/niveau breakdown but the format is undocumented.
11. **`R_SitFam` code `V`** label is `Veuf | veuve` (with spaces/pipe as stored).
12. Typos preserved as-is from source (e.g. `Inpecteurs`, `GENIE MACANIQUE`). Fix on import if desired.
13. Some `DATAIDENTIFPERSONNEL` fields have no dedicated lookup (e.g. `GENRE`, phone formats) — no value list available for them.

---

## R_CADRE — 115 rows

Schema: CD_CADRE Text(255) | CD_CORPS Text(255) | LL_CADRE Text(255) | LA_CADRE Text(255) | CD_CATEG Text(255)

| CD_CADRE | CD_CORPS | LL_CADRE | LA_CADRE | CD_CATEG |
|---|---|---|---|---|
| 100001 | 1000 | Professeurs de l'enseignement superieur | أستاذ التعليم العالي | 10 |
| 100002 | 1000 | Maitre de conferences |  | 10 |
| 100003 | 1000 | Maitres assistants |  | 10 |
| 100004 | 1000 | Assistants | مساعد | 10 |
| 100099 | 1000 |   | NULL | 10 |
| 100101 | 1001 |   | NULL | 10 |
| 100102 | 1001 |   | NULL | 10 |
| 100103 | 1001 |   | NULL | 10 |
| 100201 | 1002 | Professeur de l'Enseignement Superieur |  | 10 |
| 100202 | 1002 | Professeur Habilite |  | 10 |
| 100203 | 1002 | Professeur Assistant | أستاذ مساعد | 10 |
| 100301 | 1003 |   | NULL | 10 |
| 100302 | 1003 |   | NULL | 10 |
| 100303 | 1003 |   | NULL | 10 |
| 110101 | 1101 | Inspecteurs principaux | مفتش رئيسي | 11 |
| 110102 | 1101 | Inpecteurs de l'enseignement secondaire | مفتش التعليم الثانوي | 11 |
| 110103 | 1101 | Inspecteur adjoint de l'enseignement du 1er degre | مفتش مساعد للتعليم الدرجة الأولى | 11 |
| 110104 | 1101 | Inspecteurs de l'enseignement primaire | مفتش التعليم الابتدائي | 11 |
| 110201 | 1102 | Professeurs du second cycle de l'enseignement secondaire | أستاذ السلك الثاني للتعليم الثانوي | 11 |
| 110202 | 1102 | Professeurs du 1er cycle de l'enseignement secondaire | أستاذ السلك الأول للتعليم الثانوي | 11 |
| 110203 | 1102 | Instituteurs | معلم | 11 |
| 110204 | 1102 | Regroupement de grades de conseiller et de moniteur |  | 11 |
| 110301 | 1103 | Inspecteurs des services economiques | مفتش المصالح الاقتصادية | 11 |
| 110302 | 1103 | Intendants | ممون | 11 |
| 110303 | 1103 | Economes | مقتصد | 11 |
| 110304 | 1103 | Adjoint des services economiques | مساعد المصالح الاقتصادية | 11 |
| 110305 | 1103 | Secretaires des services economiques | كاتب المصالح لاقتصادية | 11 |
| 110401 | 1104 | Inspecteurs en orientation et planification de l'education | مفتش التوجيه والتخطيط | 11 |
| 110402 | 1104 | Conseillers en orientation et planification de l'education | مستشار في التوجيه والتخطيط | 11 |
| 110403 | 1104 | Cadre des adjoints en orientation et planification |  | 11 |
| 110501 | 1105 | Conservateurs des bibliotheques et archives |  | 11 |
| 110502 | 1105 | Conservateurs adjoints des bibliotheques et archives |  | 11 |
| 110503 | 1105 | Documentalistes de l'education nationale |  | 11 |
| 110599 | 1105 |   | NULL | 11 |
| 110601 | 1106 | Surveillants d'externat et d'internat | حارس عام للخارجية والداخلية | 11 |
| 110701 | 1107 | Preparateurs des laboratoires scolaires et universitaires | محضر المختبرات المدرسية والجامعية | 11 |
| 110801 | 1108 | inspecteurs peda. Ens. primaire | مفتش التعليم الابتدائي | 11 |
| 110802 | 1108 | inspecteurs peda. Ens. Secondaire collégial | مفتش التعليم الثانوي | 11 |
| 110803 | 1108 | inspecteurs peda. Ens. Secondaire qualifiant | مفتش التعليم الثانوي التأهيلي | 11 |
| 110901 | 1109 | Professeur de l enseig primaire | أستاذ التعليم الابتدائي | 11 |
| 110902 | 1109 | Professeur de l enseig secondaire collegial | أستاذ التعليم الثانوي الإعدادي | 11 |
| 110903 | 1109 | Professeur de l enseig secondaire qualif | أستاذ التعليم الثانوي التأهيلي | 11 |
| 110904 | 1109 | PROFESSEUR AGREGE DE L'ENSEIG.SECONDAIRE QUALIF | أستاذ مبرز للتعليم الثانوي التأهيلي | 11 |
| 111001 | 1110 | Intendant | ممون | 11 |
| 111002 | 1110 | INSPECTEUR DES SERVICES MATERIELS ET FINANCIERS | مفتش المصالح المادية والمالية | 11 |
| 111101 | 1111 | Conseiller en orientation de l'éducation | مستشار في التوجيه التربوي | 11 |
| 111102 | 1111 | Inspecteur en orientation de l'éducation | مفتش في التخطيط التربوي | 11 |
| 111103 | 1111 | Conseiller en planification de l'éducation | مستشار في التخطيط التربوي | 11 |
| 111104 | 1111 | Inspecteur en planification de l'éducation | مفتش في التوجيه التربوي | 11 |
| 111201 | 1112 | Attaché Pédagogique | ملحق تربوي | 11 |
| 111202 | 1112 | ATTACHE D'ECONOMIE ET D'ADMINISTRATION | ملحق الادارة والاقتصاد | 11 |
| 111203 | 1112 | ATTACHE SOCIAL | ملحق اجتماعي | 11 |
| 111204 | 1112 | ADMINISTRATEUR PEDAGOGIQUE | متصرف تربوي | 11 |
| 130301 | 1303 | Corps de l'inspection generale des Finances | NULL | 13 |
| 980001 | 9800 | Administrateurs |  | 98 |
| 980002 | 9800 | Administrateur adjoint |  | 98 |
| 980003 | 9800 | Redacteurs | محرر | 98 |
| 980004 | 9800 | Secretaires | كاتب | 98 |
| 980005 | 9800 | Agents d'execution |  | 98 |
| 980006 | 9800 | Agents de service | عون خدمة | 98 |
| 980101 | 9801 | Agents publics |  | 98 |
| 980201 | 9802 | Chefs d'ateliers |  | 98 |
| 980202 | 9802 | Agents de maitrise |  | 98 |
| 980203 | 9802 | Agents specialises |  | 98 |
| 980204 | 9802 | Aides imprimeurs |  | 98 |
| 980205 | 9802 | Agents de manutention |  | 98 |
| 980299 | 9802 |   | NULL | 98 |
| 990099 | 9900 |   | NULL | 99 |
| 990101 | 9901 | Emploi superieur d'ingenieur General |  | 99 |
| 990102 | 9901 | Ingenieur en chef |  | 99 |
| 990103 | 9901 | Ingenieurs d'Etat | مهندس دولة | 99 |
| 990104 | 9901 | Ingenieurs d'application | مهندس تطبيقي | 99 |
| 990105 | 9901 | Emploi superieur d'architecte general |  | 99 |
| 990106 | 9901 | Architecte en chef |  | 99 |
| 990107 | 9901 | Architectes |  | 99 |
| 990201 | 9902 | Analystes concepteurs |  | 99 |
| 990202 | 9902 | Analystes |  | 99 |
| 990203 | 9902 | Programmeurs |  | 99 |
| 990204 | 9902 | Moniteur |  | 99 |
| 990205 | 9902 | Operateurs |  | 99 |
| 990301 | 9903 | Informatistes |  | 99 |
| 990400 | 9904 | Regroupement des grades de techniciens |  | 99 |
| 990501 | 9905 | Professeurs de l'enseignement superieur | أستاذ التعليم العالي | 99 |
| 990502 | 9905 | Maitres de conference |  | 99 |
| 990503 | 9905 | Maitres assistants |  | 99 |
| 990504 | 9905 | Assistant | مساعد | 99 |
| 990601 | 9906 | Membres de cabinet |  | 99 |
| 990602 | 9906 | Personnel de bureau |  | 99 |
| 990603 | 9906 | Personnel de maison |  | 99 |
| 990701 | 9907 | Civilistes |  | 99 |
| 990702 | 9907 | Agents a contrat |  | 99 |
| 990801 | 9908 | Agents permanents |  | 99 |
| 990901 | 9909 | Cadre des inspecteurs de la formation professionnelle |  | 99 |
| 990902 | 9909 | Cadre des conseillers en orientation et en planification professionnelle |  | 99 |
| 990903 | 9909 | Cadre des professeurs |  | 99 |
| 990904 | 9909 | Cadre des chefs de travaux |  | 99 |
| 991001 | 9910 | Professeurs de l'Enseignement Superieur | أستاذ التعليم العالي | 99 |
| 991002 | 9910 | Professeurs Habilites |  | 99 |
| 991003 | 9910 | Professeurs Assistants | أستاذ مساعد | 99 |
| 991101 | 9911 | MEDECIN |  | 99 |
| 991102 | 9911 | PHARMACIEN |  | 99 |
| 991103 | 9911 | CHURIGIEN DENTISTE |  | 99 |
| 991201 | 9912 | MEDECIN VETERINAIRE |  | 99 |
| 991301 | 9913 | ADMINISTRATEUR |   | 99 |
| 991302 | 9913 | ADMINISTRATEUR |   | 99 |
| 991401 | 9914 |   |   | 99 |
| 991501 | 9915 |   |   | 99 |
| 991601 | 9916 |   |   | 99 |
| 991701 | 9917 |   |   | 99 |
| 991702 | 9917 |   |   | 99 |
| 991703 | 9917 |   |   | 99 |
| 991704 | 9917 |   |   | 99 |
| 991705 | 9917 |   |   | 99 |
| 991706 | 9917 |   |   | 99 |
| 999900 | 9999 |   |   | 99 |

## R_CentreForm — 59 rows

Schema: NOM_ETABL Text(255)

| NOM_ETABL |
|---|
| CFI AGADIR IDA OUTANANE |
| CFI AL HOCEIMA |
| CPR MEKNES |
| ENS MEKNES |
| CFI MEKNES |
| CFI BENI MELLAL |
| CFI BENSLIMANE |
| CFI BOULMANE |
| CPR CASA - ANFA |
| ENS AIN CHOK HAY EL HASSANI |
| CFI HAY EL HASSANI |
| CPR EL JADIDA |
| CFI EL JADIDA |
| CFI EL KALAA DES SRAGHNA |
| CFI ERRACHIDIA |
| CFI ESSAOUIRA |
| CPR FES |
| ENS FES |
| CFI FES |
| CFI GUELMIM |
| CPR INZEGANE AIT MELLOUL |
| CPR KENITRA |
| CFI KENITRA |
| CFI KHEMISSET |
| CFI KHENIFRA |
| CFI KHOURIBGA |
| CFI LAAYOUNE |
| CFI LARACHE |
| CPR MARAKECH |
| ENS MARRAKECH |
| CFI MARRAKECH |
| ENSET MOHAMMADIA |
| CFI NADOR |
| CFI OUARZAZATE |
| CPR OUJDA ANGAD |
| CFI OUJDA ANGAD |
| CPR RABAT |
| CENTRE NATIONALDE FORMATION DES INSPECTEURS |
| CENTRE D'ORIENTATION ET DE PLANIFICATION |
| ENS RABAT |
| ENSET RABAT |
| CFI RABAT |
| CPR SAFI |
| CFI SAFI |
| CFI SEFROU |
| CENTRE  DE TECHNOLOGIE SEFROU |
| CFI SETTAT |
| CPR DE TECHNOLOGIE SETTAT |
| CFI SIDI KACEM |
| CPR TANGER ASSILAH |
| CFI TANGER ASSILAH |
| CPR TANGER |
| CFI TAROUDANT |
| CFI TATA |
| CPR TAZA |
| CFI TAZA |
| CFI TETOUN |
| CFI TIZNIT |
| ENS TETOUAN |

## R_CYCLE — 12 rows

Schema: CD_CYCLE Text(255) | LL_CYCLE Text(255) | LA_CYCLE Text(255) | flag Text(255)

| CD_CYCLE | LL_CYCLE | LA_CYCLE | flag |
|---|---|---|---|
| 00 | Enseignement Préscolaire | التعليم الأولي | NULL |
| 10 | PRIMAIRE |  الابتدائي | NULL |
| 2A | Enseignement Secondaire collégial | التعليم الثانوي الإعدادي | NULL |
| 3A | Enseignement Secondaire qualifiant | التعليم الثانوي التأهيلي | NULL |
| 4A | Classes Préparatoires aux Grandes Ecoles (CPGE) | الأقسام التحضيرية للمعاهد العليا | NULL |
| 4B | Brevet de Technicien Supérieur (BTS) | شهادة التقني العالي | NULL |
| 5A | Cycle de formation des enseignants | سلك تكوين المدرسين | 2 |
| 5B | Cycle d'agrégation | سلك التبريز | 3 |
| 5C | Cycle de formation des cadres de l'administration | سلك تكوين أطر هيئة الإدارة | 4 |
| 5D | Cycle de formation des cadres d'orientation et de planificat | سلك تكوين أطرالتوجيه والتخطيط التربوي | 1 |
| 5E | Cycle de formation des inspecteurs pédagogiques | سلك تكوين أطر هيئة التفتيش التربوي | 5 |
| 99 | Classes à besoin spécifique | أقسام ذوي الاحتياجات الخاصة | NULL |

## R_DipProf — 22 rows

Schema: CD_DIPP Text(255) | LL_DIPP Text(255) | LA_DIPP Text(255)

| CD_DIPP | LL_DIPP | LA_DIPP |
|---|---|---|
| 00 | NEANT | NULL |
| 01 | CERTIFICAT D'APTITUDE PEDAGOGIQUE | ش.الأهلية التربوية |
| 02 | C.E.N.M. | ش.الدروس العادية |
| 03 | C.E.N.I | ش.الدروس العادية لأساتذة الإبتدائي |
| 04 | EXAMEN DE SORTIE DU C.F.I | دبلـــوم التخرج مركز تكويــن المعلمين |
| 05 | CAPES | شهادة الكفاءة التربوية |
| 20 | CERTIFICAT D'APTITUDE PEDAG.PROFESSIONNEL | ش.الأهلية التربوية المهنية |
| 21 | EXAMEN DE SORTIE DU C.P.R. | دبلوم التخرج من المركز التربوي الجهوي |
| 22 | DIPL.ECOLE NORMALE SUPERIEURE | د.المدرسة العليا للأساتذة |
| 23 | DIPL.FAC.SCIENCES DE L'EDUCATION | د.كلية علوم التربية |
| 24 | EXAMEN DE SORTIE CY.SPE.MAROC | امتحان التخرج من السلك الخاص بالمغرب |
| 25 | EXAMEN DE SORTIE CY.SPE.ETRANGER | امتحان التخرج من السلك الخاص بالخارج |
| 26 | C.A.P.E.S. DU 1ER CYCLE | ش.الأهلية التربوية للتعليم الثانوي (سلك 1) |
| 27 | C.A.P.E.S 2EME CYCLE | ش.الأهلية التربوية للتعليم الثانوي (سلك 2) |
| 31 | CERTIFICAT D'AGREGATION | شهادة التبريز |
| 38 | Certificats d'études speciales (ou équivalent) | شهادة الدراسات الخاصة (أو ما يعادلها) |
| 40 | DIPL. DES INSPECTEURS DE L' ENS. SECONDAIRE | دبلوم مفتش التعليم الثانوي |
| 41 | DIPL. DES INSPECTEURS DE L' ENS. PRIMAIRE | دبلوم مفتش التعليم الإبتدائي |
| 60 | PLANIFICATION OU ORIENTATION | دبلوم مستشار في التوجيه أو التخطيط التربوي |
| 97 | CERTIFICAT 3EME ANNEE A L'ENS | شهادة السنة الثالثة للمدرسة العليا للأساتذة |
| 98 | DIP D'INSP/ORIENT/PLANIF/EDUC | دبلوم مفتش في التوجيه أو التخطيط التربوي |
| 99 | AUTRE DIPLÔME | شهادة أخرى |

## R_DipSCol — 25 rows

Schema: CD_DIPS Text(255) | LL_DIPS Text(255) | LA_DIPS Text(255)

| CD_DIPS | LL_DIPS | LA_DIPS |
|---|---|---|
| 01 | CERTIFICAT DE L'ENS.PRIMAIRE | ش.الدروس الابتدائية |
| 02 | CERTIFICAT DE L'ENS.SECONDAIRE COLLEGIAL | ش.التعليم الثانوي الاعدادي |
| 03 | BACCALAUREAT OU EQUIVALENT | الباكا لو ريا أو ما يعادلها |
| 04 | D.E.U.G | شهادة الدرسات الجامعية العامة (D.E.U.G) |
| 05 | LICENCE OU EQUIVALENT | الإجازة أو ما يعادلها |
| 06 | MASTERS | الماستر |
| 07 | D.E.S.A | دبلوم الدراسات العليا المعمقة (D.E.S.A) |
| 09 | D.E.S.S | دبلوم الدراسات العليا المتخصصة (D.E.S.S) |
| 10 | MAITRISE | الميتريز |
| 11 | DIPL. d'études approffondies (D.E.A) | دبلوم الدراسات  المعمقة (D.E.A) |
| 12 | DIPL. de technicien | دبلوم التقني |
| 13 | DIPL.D'ETUDES APPROFONDIES | د.الدراسات المعمقة |
| 14 | DIPL.D'ETUDES SUPPERIEURES | د.الدراسات العليا |
| 15 | DIPL.D'INGENIEUR OU EQUIVALENT | د.مهندس أو ما يعادله |
| 16 | DIPL. DE L'.I.S.P | دبلوم المعهد العالي للصحافة |
| 17 | DIPL. DE TECHNICIEN SUPERIEUR | شهادة التقني العالي |
| 20 | DOCTORAT D'ETAT OU EQUIVALENT | دكتوراه الدولة أو ما يعادلها |
| 21 | DOCTORAT NATIONAL | الدكتوراه الوطنية |
| 22 | DOCTORAT Français | الدكتوراة الفرنسية |
| 23 | Doctorat de 3 ème cycle (D.E.S) | دكتورة السلك 3  (D.E.S) |
| 30 | DIPL.  DE L'.E.N.A | دبلوم التخرج من المدرسة الوطنية للإدارة |
| 31 | DIPL.  DE L'.E.S.I | دبلوم مدرسة علوم الإعلام |
| 32 | DIPL. DE L'.I.A.H |  دبلوم معهد التهيئة والتعمير |
| 33 | NEANT | NULL |
| 99 | AUTRE DIPLÔME | شهادة أخرى |

## R_Discip — 54 rows

Schema: CD_Discip Text(255) | LL_DISCIP Text(255) | LA_DISCIP Text(255) | Type Byte

| CD_Discip | LL_DISCIP | LA_DISCIP | Type |
|---|---|---|---|
| 0000 | NEANT | لاشئ | NULL |
| 0010 | LINGUISTIQUE | اللسانيات | NULL |
| 0011 | ARABE | اللغة العربية | NULL |
| 0012 | FRANCAIS | اللغة الفرنسية | NULL |
| 0013 | ANGLAIS | اللغة الإنجليزية | NULL |
| 0014 | ESPAGNOL | اللغة الإسبانية | NULL |
| 0015 | ALLEMAND | اللغة الألمانية | NULL |
| 0016 | ITALIEN | اللغة الإيطالية | NULL |
| 0017 | AMAZIGHIA | اللغة الأمازيغية | NULL |
| 0018 | HISTOIRE GEOGRAPHIE | الاجتماعيات | NULL |
| 0019 | MATHEMATIQUES | الرياضيات | NULL |
| 0020 | SCIENCES DE LA VIE ET DE LA TERRE | علوم الحياة والأرض | NULL |
| 0021 | SCIENCES AGRONOMIQUES | العلوم الزراعية | NULL |
| 0022 | SCIENCES ECONOMIQUES ET GESTION | علوم الإقتصاد | NULL |
| 0023 | PHYSIQUE CHIMIE | الفيزياء والكيمياء | NULL |
| 0024 | EDUCATION ISLAMIQUE | التربية الإسلامية | NULL |
| 0025 | FIKH AL ISLAMI | الفقه والأصول | NULL |
| 0026 | EDUCATION PHYSIQUE | التربية البدنية | NULL |
| 0027 | EDUCATION FAMILIALE | التربية الأسرية | NULL |
| 0028 | EDUCATION PLASTIQUES | التربية التشكيلية | NULL |
| 0029 | EDUCATION MUSICALE | التربية الموسيقية | NULL |
| 0030 | INFORMATIQUE | المعلوميات | NULL |
| 0033 | TECHNOLOGIE INDUSTRIELLE | التكنولوجيا | NULL |
| 0034 | TECHNOLOGIE AGRICOLE | التكنولوجيا الزراعية | NULL |
| 0035 | DOCUMENTATION | التوثيق | NULL |
| 0036 | PHILOSOPHIE | الفلسفة | NULL |
| 0037 | TRADUCTION | الترجمة | NULL |
| 0038 | SCIENCES ET TECHNOLOGIES ELECTRIQUES | العلوم والتكنولوجيا الالكترونية | NULL |
| 0039 | SCIENCES ET TECHNOLOGIES MECANIQUES | العلوم والتكنولوجيا الميكانيكة | NULL |
| 0111 | CULTURE ARTISTIQUE | الثقافة التشكيلية و تاريخ الفن | NULL |
| 0112 | ART ET INDUSTRIE GRAPHIQUE | NULL | NULL |
| 0113 | GENIE MACANIQUE | الهندسة الميكانيكية | NULL |
| 0114 | GENIE ELECTRIQUE ET ELECTRONIQUE | الهندسة الكهربائية والالكترونية | NULL |
| 0115 | GENIE ELECTRIQUE ET ELECTROTECHNIQUE | NULL | NULL |
| 0116 | GENIE INDUSTRIEL DES PLASTIQUES ET COMPOSITES | NULL | NULL |
| 0117 | BATIMENT ET GENIE CIVIL | NULL | NULL |
| 0118 | FONDERIE | NULL | NULL |
| 0119 | DEPOT ET ENTRETIEN | المستودع والصيانة | NULL |
| 0120 | ENTRETIEN MATERIEL INFORMATIQUE | صيانة الآلات المعلومياتية | NULL |
| 0310 | BIOLOGIE | البيولوجيا | NULL |
| 0311 | GEOLOGIE | الجيولوجيا | NULL |
| 0312 | TERMINOLOGIE | NULL | NULL |
| 0313 | COORDINATION | NULL | NULL |
| 0314 | LEGISLATION | التشريع | NULL |
| 0316 | METHODOLOGIE | NULL | NULL |
| 0317 | PHYSIOLOGIE | الفيزيولوجيا | NULL |
| 0318 | SCIENCE DE L'EDUCATION | علوم التربية | NULL |
| 0319 | ETYMOLOGIE | NULL | NULL |
| 0320 | AUDIO_VISUEL | السمعي البصري | NULL |
| 0321 | DIDACTIQUE | الديداكتيك | NULL |
| 0322 | SCIENCE ET TECHNIQUE ADMINISTRATIVE | العلوم والتقنيات الادارية | NULL |
| 0323 | AUDIO-VISUEL | NULL | NULL |
| 0324 | Sciences de l’ingénieur | علوم المهندس | NULL |
| 9999 | Autres disciplines | آخر | NULL |

## R_DIVISION — 15 rows

Schema: CD_DIVISION Long | CD_ENTADM Long | LL_DIVISION Text(255)

| CD_DIVISION | CD_ENTADM | LL_DIVISION |
|---|---|---|
| 1 | 1 | Division11 |
| 2 | 1 | Division12 |
| 3 | 1 | Division13 |
| 4 | 2 | Division21 |
| 5 | 2 | Division22 |
| 6 | 2 | Division23 |
| 7 | 3 | Division31 |
| 8 | 3 | Division32 |
| 9 | 3 | Division33 |
| 10 | 4 | Division41 |
| 11 | 5 | Division51 |
| 12 | 6 | Division61 |
| 13 | 6 | Division62 |
| 14 | 5 | Division52 |
| 15 | 4 | Division42 |

## R_ENTADM — 0 rows

Schema: CD_ENTADM Long | LL_ENTADM Text(255)

_Empty table (columns only)._

## R_FILIERE — 12 rows

Schema: CD_FILIERE Text(255) | LIB_Filière Text(255) | la_filiere Text(255)

| CD_FILIERE | LIB_Filière | la_filiere |
|---|---|---|
| 1 | Général | العام |
| 10 | Formation des Cadres | تكوين الأطر |
| 11 | Classes à Besoins Spécifiques | أقسام ذوي الاحتياجات الخاصة |
| 12 | ENF | NULL |
| 2 | Originel | الأصيل |
| 3 | Technique | NULL |
| 4 | Lettres et Sciences Humaines | الآداب والعلوم الإنسانية |
| 5 | Sciences | العلوم |
| 6 | Enseignement Originel | التعليم الأصيل |
| 7 | Technique | التقني |
| 8 | Préscolaire Moderne | التعليم الأولي العصري |
| 9 | Post Bac | قبل الباكلوريا |

## R_FONCT — 138 rows

Schema: CD_Fonc Text(255) | LL_FONC Text(255) | LA_Fonc Text(255) | Flag Text(255)

| CD_Fonc | LL_FONC | LA_Fonc | Flag |
|---|---|---|---|
| 9999 | SANS FONCTION | بدون مهمة |  |
| A001 | Adjoint au Directeur | مدير مساعد | A |
| A002 | ADJOINT ECONOME | مساعد مقتصد | A |
| A003 | AGENT DE SERVICE | عون خدمة | S |
| A004 | AGENT D'EXECUTION | عون تنفيد | S |
| A005 | AIDE CUISINIER | مساعد طباخ | S |
| A006 | AIDE LINGERE | مساعد منظف | S |
| A007 | ANALYSTE | محلل | A |
| A008 | Analyste concepteur général | محلل مخطط عام | A |
| A009 | ANIMATEUR D'EDUCATION PHYSIQUE | منشط التربية البدنية | E |
| A010 | ANIMATEUR PEDAGOGIQUE | منشط تربوي | E |
| A011 | Architecte général | مهندس معماري عام | A |
| A012 | ARCHIVISTE |  أمين محفوظات | A |
| B001 | BALAYEUR | منظف | S |
| B002 | BIBLIOTHECAIRE | قيم على الخزانة | A |
| C001 | CADRE A LA DELEGATION | إطار في المديرية | A |
| C002 | CADRE A L'ACADEMIE | إطار في الأكاديمية | A |
| C003 | CADRE DE DIRECTION CENTRALE | إطار في الإدارة المركزية | A |
| C004 | CARTOGRAPHE | خرائطي(ة) | A |
| C005 | CENSEUR AU CFI | ناظر بمركز تكوين المعلمين | A |
| C006 | CENSEUR AU CPR | ناظر بالمركز التربوي الجهوي | A |
| C007 | CENSEUR AU Lycee | ناظر ثانوية | AP |
| C008 | CHARGE DE COURS | مكلف بالدروس | E |
| C009 | charge de fonction | مكلف بمهمة | A |
| C010 | CHARGE D'ETUDE | مكلف بالدراسة | A |
| C011 | CHARGE D'INSPECTION PEDAGOGIQUE | مكلف  بالتفتيش | I |
| C012 | CHAUFFEUR | سائق | S |
| C013 | COMPTABLE | محاسب | A |
| C014 | CONCIERGE | حارس | S |
| C015 | Conseiller à la communication | مستشار في الاتصال | A |
| C016 | Conseiller économique | مستار اقتصادي | A |
| C017 | CONSEILLER EN ORIENTATION | مستشار في التوجيه | A |
| C018 | CONSEILLER EN PLANIFICATION | مستشار في التخطيط | A |
| C019 | Conseiller juridique | مستشار قانوني | A |
| C020 | CONSEILLER PEDAGOGIQUE | مستشار تربوي | I |
| C021 | conseiller technique | مستشار تقني | A |
| C022 | coordinateur d'inspection | مفتش منسق | I |
| C023 | CUISINIER | طباخ | S |
| C024 | CENSEUR AU CRMEF | ناظر بالمركز  الجهوي لمهن التربية و التكوين | A |
| C025 | CHARGE DE DIRECTION CENTRALE |  مكلف بالمديرية المركزية | A |
| C026 | CHARGE DE DIRECTION AREF |  مكلف بالأكاديمية | A |
| C027 | CHARGE DE DIRECTION PROVINCIALE | مكلف بالمديرية الإقليمية | A |
| C028 | CHEF DE DIVISION | رئيس قسم | A |
| C029 | CHARGE DE DIVISION | مكلف بقسم | A |
| C030 | CHEF DE TRAVAUX AU LYCEE | رئيس الأشغال بثانوية | AP |
| C031 | CHARGE DE SERVICE | مكلف بمصلحة | A |
| C032 | CHARGE DE BUREAU | مكلف بمكتب | A |
| C033 | CHEF DE SERVICE | رئيس مصلحة | A |
| C034 | CHEF DE BUREAU | رئيس مكتب | A |
| C035 | CHEF D'UNITE | رئيس وحدة | A |
| C036 | CHEF DE CABINET | رئيس الديوان | A |
| C037 | CADRE A LA DIRECTION PROVINCIALE | إطار في المديرية الإقليمية | A |
| C038 | COORDINATEUR D'INSPECTION REGIONALE | تنسيق التفتيش الجهوي | I |
| C039 | COORDINATEUR D'INSPECTION REGIONALE SPECIALISEE | تنسيق التفتيش الجهوي التخصصي | I |
| D001 | DACTYLOGRAPHE | راقن(ة) | A |
| D002 | DIRECTEUR PROVINCIAL | مدير اقليمي | A |
| D003 | DIRECTEUR ADJOINT  DE L'ACADEMIE | مدير مساعد بالأكاديمية | A |
| D004 | Directeur adjoint CPR | مدير مساعد بالمركز التربوي الجهوي | A |
| D005 | Directeur Adjoint de CNFI | مدير مساعد بالمركز الوطني لتكوين المفتشين | A |
| D006 | Directeur Adjoint de COPE | مدير مساعد بمركز التوجيه والتخطيط التربوي | A |
| D007 | Directeur adjoint ENS | مدير مساعد بالمدرسة العليا للأساتذة | A |
| D008 | DIRECTEUR CENTRAL | مدير | A |
| D009 | DIRECTEUR D'ACADEMIE | مدير أكاديمية | A |
| D010 | Directeur de CFI | مدير مركز تكوين المعلمين | A |
| D011 | Directeur de CNFI | مدير المركز الوطني لتكوين المفتشين | A |
| D012 | Directeur de Collège | مدير إعدادية | AP |
| D013 | Directeur de COPE | مدير مركز التوجيه والتخطيط التربوي | A |
| D014 | Directeur de CPR | مدير المركز التربوي الجهوي | A |
| D015 | DIRECTEUR DE L'ECONOMAT REG. | مدير مقتصدية جهوية | A |
| D016 | Directeur de Lycée | مدير ثانوية | AP |
| D017 | Directeur de Secteur Scolaire | مدير مجموعة مدرسية | AP |
| D018 | Directeur d'E.N.S | مدير المدرسة العليا للأساتذة | A |
| D019 | Directeur d'Ecole Primaire | مدير مدرسة ابتدائية | AP |
| D020 | Directeur des études A L'ENS | مدير الدروس بالمدرسة العليا للأساتذة | A |
| D021 | Directeur des études AU CFI | مدير الدراسات بمركز تكوين المعلمين | A |
| D022 | Directeur des études AU CPR | مدير الدروس بالمركز التربوي الجهوي | A |
| D023 | Directeur d'institut de technologie | مدير معهد للتكنولوجيا | A |
| D024 | DOCUMENTALISTE | موثق | A |
| D025 | DIRECTEUR PROVINCIAL | مدير إقليمي | A |
| D026 | DIRECTEUR CRMEF | مدير  المركز  الجهوي لمهن التربية و التكوين | A |
| D027 | DIRECTEUR ADJOINT CRMEF | مدير مساعد بالمركز  الجهوي لمهن التربية و التكوين | A |
| D030 | DIRECTEUR DES ETUDES | مدير الدروس | AP |
| E001 | ENSEIGNANT EN CLASSE | التدريس | EN |
| E002 | ENSEIGNANT EN SURNOMBRE | التدريس | EN |
| E020 | ELECTRICIEN | كهربائي | S |
| F001 | FEMME DE MENAGE | منظفة | S |
| F009 | FONCTION ADMINISTRATIVE | مهام إدارية | A |
| G001 | GARDIEN | حارس | S |
| G002 | GUIDE D'INSPECTION | مرشد التفتيش  | I |
| I001 | INFIRMIER | ممرض(ة) | A |
| I002 | Ingenieur général | مهندس عام | A |
| I003 | INSPECT. POUR ECOLE CORANIQUE | مفتش الكتاتيب القرآنية | I |
| I004 | INSPECTEUR EN ORIENTATION | مفتش في التوجيه التربوي | A |
| I005 | INSPECTEUR EN PLANIFICATION | مفتش في التخطيط | A |
| I006 | INSPECTEUR PEDAGOGIQUE | مفتش تربوي | I |
| I007 | INTENDANT/ECONOME | ممون | A |
| I008 | INSPECTEUR DES SERVICES MATER. ET FIN.  | NULL | I |
| I009 | INSPECTEUR GENERAL | مفتش عام | I |
| J001 | JARDINIER | بستاني | S |
| M001 | MACON | بناء | S |
| M002 | MAGASINIER | أمين مخزن | S |
| M003 | MENUISIER | نجار | S |
| M004 | MONITEUR | مدرب | E |
| M005 | MINISTRE | وزير |  |
| P001 | PEINTRE | صباغ | S |
| P002 | PHOTOGRAPHE | مصور | S |
| P003 | PLOMBIER | رصاص | S |
| P004 | PREPARATEUR DE LABO. PHYSIQUE | محضر مختبرات الفزياء | A |
| P005 | PREPARATEUR LABO. SCIENCES NAT | محضر مختبرات العلوم الطبيعية | A |
| P006 | Professeur de l'enseignement supérieur | أستاذ التعليم العالي | E |
| P007 | PROGRAMMEUR | مبرمج | A |
| P009 | PERSONNEL DE SERVICE | عون خدمة | S |
| P010 | PROFESSEUR ACCOMPAGNATEUR | الأستاذ المصاحب  | E |
| R001 | REPARATEUR MOBILIERS SCOLAIRES | مكلف بصيانة المعدات المدرسية | A |
| R002 | RESPONSABLE DES EXAMENS DU BAC. | مكلف بامتحانات البكالوريا | A |
| R003 | RESPONSABLE THEATRE SCOLAIRE | مكلف بالمسرح المدرسي | A |
| R004 | RESPONSABLE CELLULE D'INSPECTION | منسق خلية التفتيش  | I |
| S000 | sans fonction | بدون مهمة |  |
| S001 | SECRETAIRE | كاتب(ة) | A |
| S002 | Secretaire général de L'ENS | كاتب عام بالمدرسة العليا للأساتذة | A |
| S003 | Secretaire Général du CNFI | كاتب عام بالمركز الوطني لتكوين المفتشين | A |
| S004 | Secretaire Général du COPE | كاتب عام بمركز التوجيه والتخطيط التربوي | A |
| S005 | Secretaire Général du CPR | كاتب عام بالمركز التربوي الجهوي | A |
| S006 | SECRETAIRE GENERAL DU MINISTERE DE L'EDUCATION | كاتب عام | A |
| S007 | STANDARDISTE |  عامل المقسم الهاتفي | S |
| S008 | SURVEILLANT D'INTERNAT | حارس  للداخلية | AP |
| S009 | SURVEILLANT EXTERNAT(REPETITEUR) | حارس  للخارجية | AP |
| S010 | SURVEILLANT GENERAL AU COLLEGE | حارس عام بالإعدادية | AP |
| S011 | SURVEILLANT GENERAL CFI | حارس عام بمركز تكوين المعلمين | A |
| S012 | SURVEILLANT GENERAL CPR | حارس عام بالمركز التربوي الجهوي | A |
| S013 | SURVEILLANT GENERAL D'EXTERNAT | حارس عام للخارجية | AP |
| S014 | Surveillant Général d'Externat au collège | حارس عام للخارجية بإعدادية | AP |
| S015 | Surveillant Général d'Externat au Lycee | حارس عام للخارجية بثانوية | AP |
| S016 | SURVEILLANT GENERAL D'INTERNAT | حارس عام للداخلية | AP |
| S017 | SURVEILLANT GL. INTERNAT CFI | حارس عام للداخلية بمركز تكوين المعلمين | A |
| S018 | SECRETAIRE GENERAL CRMEF | كاتب عام المركز الجهوي لمهن التربية و التكوين | A |
| S019 | SURVEILLANT GENERAL CRMEF | حارس عام بالمركز  الجهوي لمهن التربية و التكوين | A |
| T001 | TECHNICIEN DE MAINTENANCE | تقني في الصيانة | A |

## R_GRADE — 322 rows

Schema: CD_GRADE Text(255) | CD_CATEG Text(255) | CD_CORPS Text(255) | CD_CADRE Text(255) | LL_GRADE Text(255) | LA_GRADE Text(255) | ECHELLE Text(255) | Flag Text(255)

| CD_GRADE | CD_CATEG | CD_CORPS | CD_CADRE | LL_GRADE | LA_GRADE | ECHELLE | Flag |
|---|---|---|---|---|---|---|---|
| 10000101 | 10 | 1000 | 100001 | "PROFESSEUR DE L'ENSEIGNEMENT SUPERIEUR DU GRADE ""B"" (ANCIEN.STATUT)" |  | NULL | NULL |
| 10000102 | 10 | 1000 | 100001 | "PROFESSEUR DE L'ENSEIGNEMENT SUPERIEUR DU GRADE ""A"" (ANCIEN.STATUT)" |  | NULL | NULL |
| 10000201 | 10 | 1000 | 100002 | MAITRE DE CONFERENCES (ANCIEN.STATUT) |  | NULL | NULL |
| 10000301 | 10 | 1000 | 100003 | "MAITRE ASSISTANT DU GRADE ""C"" (ANCIEN.STATUT)" |  | NULL | NULL |
| 10000302 | 10 | 1000 | 100003 | "MAITRE ASSISTANT DU GRADE ""B"" (ANCIEN.STATUT)" |  | NULL | NULL |
| 10000303 | 10 | 1000 | 100003 | "MAITRE ASSISTANT DU GRADE ""A"" (ANCIEN.STATUT)" |  | NULL | NULL |
| 10000401 | 10 | 1000 | 100004 | "ASSISTANT DU GRADE ""B"" (ANCIEN.STATUT)" |  | NULL | NULL |
| 10000402 | 10 | 1000 | 100004 | "ASSISTANT DU GRADE ""A"" (ANCIEN.STATUT)" |  | NULL | NULL |
| 10009902 | 10 | 1000 | 100099 | PROFESSEUR DE L' ENSEIGNEMENT SUPERIEUR.( STATUT DU 26/02/75 )(CBR) |  | 0 | NULL |
| 10009904 | 10 | 1000 | 100099 | MAITRE-ASSISTANT DE L' ENSEIG SUPER. ( A.S )(CBR) |  | 0 | NULL |
| 10009905 | 10 | 1000 | 100099 | ASSISTANT DE L' ENSEIGNEMENT SUPERIEUR.(A.S)(CBR) |  | 0 | NULL |
| 10010101 | 10 | 1001 | 100101 | PROF DE MEDECINE DEUXIEME GRADE (CBR) |  | 0 | NULL |
| 10010102 | 10 | 1001 | 100101 | PROF DE MEDECINE PREMIER GRADE (CBR) |  | 0 | NULL |
| 10010201 | 10 | 1001 | 100102 | PROF AGREGE DE MEDECINE(CBR) |  | 0 | NULL |
| 10010301 | 10 | 1001 | 100103 | MAITRE ASSISTANT 3EME GRADE (CBR) | الثالثة | 0 | NULL |
| 10010302 | 10 | 1001 | 100103 | MAITRE ASSISTANT 2EME GRADE (CBR) | الثانية | 0 | NULL |
| 10010303 | 10 | 1001 | 100103 | MAITRE ASSISTANT 1ER GRADE (CBR) | الأولى | 0 | NULL |
| 10020101 | 10 | 1002 | 100201 | PROF. DE L'ENSEIG. SUPERIEUR GRADE C (NOUV.STATUT) |  | NULL | NULL |
| 10020102 | 10 | 1002 | 100201 | PROF.DE L'ENSEIG.SUPERIEUR GRADE B (NOUV.STATUT) |  | NULL | NULL |
| 10020103 | 10 | 1002 | 100201 | PROF.DE L'ENSEIG.SUPERIEUR GRADE A (NOUV.STATUT) |  | NULL | NULL |
| 10020201 | 10 | 1002 | 100202 | PROF. HABILITE GRADE C (NOUV.STATUT) |  | NULL | NULL |
| 10020202 | 10 | 1002 | 100202 | PROF. HABILITE GRADE B (NOUV.STATUT) |  | NULL | NULL |
| 10020203 | 10 | 1002 | 100202 | PROF. HABILITE GRADE A (NOUV.STATUT) |  | NULL | NULL |
| 10020301 | 10 | 1002 | 100203 | PROFESSEUR ASSISTANT GRADE D (NOUV.STATUT) |  | NULL | NULL |
| 10020302 | 10 | 1002 | 100203 | PROFESSEUR ASSISTANT GRADE C (NOUV.STATUT) |  | NULL | NULL |
| 10020303 | 10 | 1002 | 100203 | PROFESSEUR ASSISTANT GRADE B (NOUV.STATUT) |  | NULL | NULL |
| 10020304 | 10 | 1002 | 100203 | PROFESSEUR ASSISTANT GRADE A (NOUV.STATUT) |  | NULL | NULL |
| 10030101 | 10 | 1003 | 100301 | PROFESSEUR DE L'ENSEIGNEMENT SUPERIEUR GRADE "C" (CBR) |  | 0 | NULL |
| 10030102 | 10 | 1003 | 100301 | PROFESSEUR DE L'ENSEIGNEMENT SUPERIEUR GRADE "B" (CBR) |  | 0 | NULL |
| 10030103 | 10 | 1003 | 100301 | PROFESSEUR DE L'ENSEIGNEMENT SUPERIEUR GRADE "A" (CBR) |  | 0 | NULL |
| 10030201 | 10 | 1003 | 100302 | PROFESSEUR AGREGE DU GRADE "C" (CBR) |  | 0 | NULL |
| 10030202 | 10 | 1003 | 100302 | PROFESSEUR AGREGE DU GRADE "B" (CBR) |  | 0 | NULL |
| 10030203 | 10 | 1003 | 100302 | PROFESSEUR AGREGE DU GRADE "A" (CBR) |  | 0 | NULL |
| 10030301 | 10 | 1003 | 100303 | PROFESSEUR ASSISTANT DU GRADE "D" (CBR) |  | 0 | NULL |
| 10030302 | 10 | 1003 | 100303 | PROFESSEUR ASSISTANT DU GRADE "C" (CBR) |  | 0 | NULL |
| 10030303 | 10 | 1003 | 100303 | PROFESSEUR ASSISTANT DU GRADE "B" (CBR) |  | 0 | NULL |
| 10030304 | 10 | 1003 | 100303 | PROFESSEUR ASSISTANT DU GRADE "A" (CBR) |  | 0 | NULL |
| 11010101 | 11 | 1101 | 110101 | INSPECTEUR PRINCIPAL (ANCIEN.STATUT) |  | NULL | NULL |
| 11010201 | 11 | 1101 | 110102 | INSPECTEUR DE L'ENSEIGNEMENT SECONDAIRE (ANCIEN.STATUT) |  | NULL | NULL |
| 11010301 | 11 | 1101 | 110103 | INSPECTEUR ADJOINT DE L'ENSEIGNEMENT DU 1ER DEGRE (ANCIEN.STATUT) |  | NULL | NULL |
| 11010401 | 11 | 1101 | 110104 | INSPECTEUR EN CHEF DE L'ENSEIGNEMENT PRIMAIRE (ANCIEN.STATUT) |  | NULL | NULL |
| 11010402 | 11 | 1101 | 110104 | INSPECTEUR DE L'ENSEIGNEMENT PRIMAIRE (ANCIEN.STATUT) |  | NULL | NULL |
| 11010499 | 11 | 1101 | 110104 | INSPECTEUR DU PRIMAIR LICENCIE |  | 10 | NULL |
| 11020101 | 11 | 1102 | 110201 | PROFESSEUR DU SECOND CYCLE DU GRADE PRINCIPAL (ANCIEN.STATUT) | الممتازة | NULL | NULL |
| 11020102 | 11 | 1102 | 110201 | PROFESSEUR DU SECOND CYCLE DU 1ER GRADE (ANCIEN.STATUT) | الأولى | NULL | NULL |
| 11020103 | 11 | 1102 | 110201 | PROFESSUR DU SECOND CYCLE DU 2EME GRADE (ANCIEN.STATUT) | الثانية | NULL | NULL |
| 11020198 | 11 | 1102 | 110201 | PROFESSEUR AGREGE DU 2ME CYCLE ( A.S ) |  | 11 | NULL |
| 11020201 | 11 | 1102 | 110202 | PROFESSEUR DU PREMIER CYCLE DE 1ER GRADE (ANCIEN.STATUT) | الأولى | NULL | NULL |
| 11020202 | 11 | 1102 | 110202 | PROFESSEUR DU PREMIER CYCLE DU 2EME GRADE (ANCIEN.STATUT) | الثانية | NULL | NULL |
| 11020203 | 11 | 1102 | 110202 | PROFESSEUR DU PREMIER CYCLE DU 3EME GRADE (ANCIEN.STATUT) | الثالثة | NULL | NULL |
| 11020301 | 11 | 1102 | 110203 | INSTITUTEUR DU 1ER GRADE (ANCIEN.STATUT) | الأولى | NULL | NULL |
| 11020302 | 11 | 1102 | 110203 | INSTITUTEUR DU 2EME GRADE (ANCIEN.STATUT) | الثانية | NULL | NULL |
| 11020303 | 11 | 1102 | 110203 | INSTITUTEUR DU 3EME GRADE (ANCIEN.STATUT) | الثالثة | NULL | NULL |
| 11020304 | 11 | 1102 | 110203 | INSTITUTEUR DU 4EME GRADE (ANCIEN.STATUT) | الرابعة | NULL | NULL |
| 11020305 | 11 | 1102 | 110203 | Grade3 | الثالثة | NULL | NULL |
| 11020401 | 11 | 1102 | 110204 | CONSEILLER DU PREMIER DEGRE (ANCIEN.STATUT) |  | NULL | NULL |
| 11020402 | 11 | 1102 | 110204 | MONITEUR (ANCIEN.STATUT) |  | NULL | NULL |
| 11030101 | 11 | 1103 | 110301 | INSPECTEUR PRINCIPAL DES SERVICES ECONOMIQUES (ANCIEN.STATUT) |  | NULL | NULL |
| 11030102 | 11 | 1103 | 110301 | INSPECTEUR DES SERVICES ECONOMIQUES (ANCIEN.STATUT) |  | NULL | NULL |
| 11030201 | 11 | 1103 | 110302 | INTENDANT (ANCIEN.STATUT) |  | NULL | NULL |
| 11030301 | 11 | 1103 | 110303 | ECONOME PRINCIPAL (ANCIEN.STATUT) |  | NULL | NULL |
| 11030302 | 11 | 1103 | 110303 | ECONOME (ANCIEN.STATUT) |  | NULL | NULL |
| 11030401 | 11 | 1103 | 110304 | ADJOINT DES SERVICES ECONOMIQUES (ANCIEN.STATUT) |  | NULL | NULL |
| 11030501 | 11 | 1103 | 110305 | SECRETAIRE D'ECONOMAT PRINCIPAL (ANCIEN.STATUT) |  | NULL | NULL |
| 11030502 | 11 | 1103 | 110305 | SECRETAIRE D'ECONOMAT (ANCIEN.STATUT) |  | NULL | NULL |
| 11030599 | 11 | 1103 | 110305 | SECRETAIRE D' ECONOMAT PRINCIPAL -ECHELLE 7- |  | 7 | NULL |
| 11040101 | 11 | 1104 | 110401 | INSPECTEUR PRINCIPAL EN ORIENTATION OU EN PLANIFICATION DE L'EDUCATION (ANCIEN.STATUT) |  | NULL | NULL |
| 11040102 | 11 | 1104 | 110401 | INSPECTEUR EN ORIENTATION OU EN PLANIFICATION DE L'EDUCATION (ANCIEN.STATUT) |  | NULL | NULL |
| 11040201 | 11 | 1104 | 110402 | CONSEILLER EN ORIENTATION OU EN PLANIFICATION DE L'EDUCATION (ANCIEN.STATUT) |  | NULL | NULL |
| 11040298 | 11 | 1104 | 110402 | CONSEILLER EN ORIENTATION SCOLAIRE |  | 9 | NULL |
| 11040301 | 11 | 1104 | 110403 | ADJOINT SPECIALISE EN ORIENTATION ET PLANIFICATION DE L'EDUCATION (ANCIEN.STATUT) |  | NULL | NULL |
| 11040302 | 11 | 1104 | 110403 | ADJIONT EN ORIENTATION ET PLANIFICATION DE L'EDUCATION (ANCIEN.STATUT) |  | NULL | NULL |
| 11050101 | 11 | 1105 | 110501 | CNSERVATEUR PRINCIPAL DES BIBLIOTHEQUES ET ARCHIVES (ANCIEN.STATUT) |  | NULL | NULL |
| 11050102 | 11 | 1105 | 110501 | CONSERVATEUR DES BIBLIOTHEQUES ET ARCHIVES (ANCIEN.STATUT) |  | NULL | NULL |
| 11050201 | 11 | 1105 | 110502 | CONSERVATEUR ADJOINT DES BIBLIOTHEQUES ET ARCHIVES (ANCIEN.STATUT) |  | NULL | NULL |
| 11050301 | 11 | 1105 | 110503 | DOCUMENTALISTE PRINCIPAL (ANCIEN.STATUT) |  | NULL | NULL |
| 11050302 | 11 | 1105 | 110503 | DOCUMENTALISTE (ANCIEN.STATUT) |  | NULL | NULL |
| 11050303 | 11 | 1105 | 110503 | DOCUMENTALISTE ADJOINT (ANCIEN.STATUT) |  | NULL | NULL |
| 11059901 | 11 | 1105 | 110599 | BIBLIOTHECAIRE- ARCHIVISTE |  | 10 | NULL |
| 11059902 | 11 | 1105 | 110599 | SECRETAIRE DOCUMENTALISTE |  | 5 | NULL |
| 11059903 | 11 | 1105 | 110599 | SECRETAIRE DOCUMENTALISTE PRINCIPAL |  | 6 | NULL |
| 11059904 | 11 | 1105 | 110599 | SECRETAIRE DOCUMENTALISTE PRINCIPAL -ECHELLE 7 |  | 7 | NULL |
| 11060101 | 11 | 1106 | 110601 | SURVEILLANT DU 1ER GRADE (ANCIEN.STATUT) | الأولى | NULL | NULL |
| 11060102 | 11 | 1106 | 110601 | SURVEILLANT DU 2EME GRADE (ANCIEN.STATUT) | الثانية | NULL | NULL |
| 11060103 | 11 | 1106 | 110601 | SURVEILLANT DU 3EME GRADE (ANCIEN.STATUT) | الثالثة | NULL | NULL |
| 11060104 | 11 | 1106 | 110601 | SURVEILLANT DU 4EME GRADE (ANCIEN.STATUT) | الرابعة | NULL | NULL |
| 11070101 | 11 | 1107 | 110701 | PREPARATEUR DU 1ERE GRADE (ANCIEN.STATUT) |  | NULL | NULL |
| 11070102 | 11 | 1107 | 110701 | PREPARATEUR DU 2EME GRADE (ANCIEN.STATUT) | الثانية | NULL | NULL |
| 11070103 | 11 | 1107 | 110701 | PREPARATEUR DU 3EME GRADE (ANCIEN.STATUT) | الثالثة | NULL | NULL |
| 11070104 | 11 | 1107 | 110701 | PREPARATEUR DU 4EME GRADE (ANCIEN.STATUT) | الرابعة | NULL | NULL |
| 11080101 | 11 | 1108 | 110801 | INSPECTEUR PEDAGOGIQUE DE L'ENSEIG.PRIMAIRE GRADE PRINCIPAL (NOUV.STATUT) | الممتازة | NULL | NULL |
| 11080102 | 11 | 1108 | 110801 | INSPECTEUR PEDAGOGIQUE DE L'ENSEIG.PRIMAIRE 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11080201 | 11 | 1108 | 110802 | INSPECTEUR PEDAGOGIQUE DE L'ENSEIG.SECONDAIRE COLLEGIAL GRADE PRINCIPAL (NOUV.STATUT) | الممتازة | NULL | NULL |
| 11080202 | 11 | 1108 | 110802 | INSPECTEUR PEDAGOGIQUE DE L'ENSEIG.SECONDAIRE COLLEGIAL 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11080301 | 11 | 1108 | 110803 | INSPECTEUR PEDAGOGIQUE DE L'ENSEIG.SECONDAIRE QUALIFIANT GRADE PRINCIPAL (NOUV.STATUT) | الممتازة | NULL | NULL |
| 11080302 | 11 | 1108 | 110803 | INSPECTEUR PEDAGOGIQUE DE L'ENSEIG.SECONDAIRE QUALIFIANT 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11090101 | 11 | 1109 | 110901 | PROFESSEUR DE L'ENSEIG.PRIMAIRE 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11090102 | 11 | 1109 | 110901 | PROFESSEUR DE LENSEIG.PRIMAIRE 2EME GRADE (NOUV.STATUT) | الثانية | NULL | NULL |
| 11090103 | 11 | 1109 | 110901 | PROFESSEUR DE L'ENSEIG.PRIMAIRE 3EME GRADE (NOUV.STATUT) | الثالثة | NULL | NULL |
| 11090201 | 11 | 1109 | 110902 | PROFESSEUR DE L'ENSEIG.SECONDAIRE COLLEGIAL 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11090202 | 11 | 1109 | 110902 | PROFESSEUR DE L'ENSEIG.SECONDAIRE COLLEGIAL 2EME GRADE (NOUV.STATUT) | الثانية | NULL | NULL |
| 11090203 | 11 | 1109 | 110902 | PROFESSEUR DE L'ENSEIG.SECONDAIRE COLLEGIAL 3EME GRADE (NOUV.STATUT) | الثالثة | NULL | NULL |
| 11090301 | 11 | 1109 | 110903 | PROFESSEUR DE L'ENSEIG.SECONDAIRE QUALIF.GRADE PRINCIPAL (NOUV.STATUT) | الممتازة | NULL | NULL |
| 11090302 | 11 | 1109 | 110903 | PROFESSEUR DE L'ENSEIG.SECONDAIRE QUALIF.1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11090303 | 11 | 1109 | 110903 | PROFESSEUR DE L'ENSEIG.SECONDAIRE QUALIF.2EME GRADE (NOUV.STATUT) | الثانية | NULL | NULL |
| 11090401 | 11 | 1109 | 110904 | PROFESSEUR AGREGE DE L'ENSEIG.SECONDAIRE QUALIF.GRADE PRINCIPAL (NOUV.STATUT) | الممتازة | NULL | NULL |
| 11090402 | 11 | 1109 | 110904 | PROFESSEUR AGREGE DE L'ENSEIG.SECONDAIRE QUALIF.1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11100101 | 11 | 1110 | 111001 | INTENDANT GRADE PRINCIPAL (NOUV.STATUT) | الممتازة | NULL | NULL |
| 11100102 | 11 | 1110 | 111001 | INTENDANT 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11100103 | 11 | 1110 | 111001 | INTENDANT 2EME GRADE (NOUV.STATUT) | الثانية | NULL | NULL |
| 11100201 | 11 | 1110 | 111002 | INSPECTEUR DES SERVICES MATERIELS ET FINANCIERS GRADE PRINCIPAL (NOUV.STATUT) | الممتازة | NULL | NULL |
| 11100202 | 11 | 1110 | 111002 | INSPECTEUR DES SERVICES MATERIELS ET FINANCIERS 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11110101 | 11 | 1111 | 111101 | CONSEILLERS EN ORIENTATION DE L'EDUCATION GRADE PRINCIPAL (NOUV.STATUT) | الممتازة | NULL | NULL |
| 11110102 | 11 | 1111 | 111101 | CONSEILLERS EN ORIENTATION DE L'EDUCATION 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11110103 | 11 | 1111 | 111101 | CONSEILLERS EN ORIENTATION DE L'EDUCATION 2EME GRADE (NOUV.STATUT) | الثانية | NULL | NULL |
| 11110201 | 11 | 1111 | 111102 | INSPECTEUR EN ORIENTATION DE L'EDUCATION GRADE PRINCIPAL (NOUV.STATUT) | الممتازة | NULL | NULL |
| 11110202 | 11 | 1111 | 111102 | INSPECTEUR EN ORIENTATION DE L'EDUCATION 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11110301 | 11 | 1111 | 111103 | CONSEILLERS EN PLANIFICATION DE L'EDUCATION GRADE PRINCIPAL (NOUV.STATUT) | الممتازة | NULL | NULL |
| 11110302 | 11 | 1111 | 111103 | CONSEILLERS EN PLANIFICATION DE L'EDUCATION 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11110303 | 11 | 1111 | 111103 | CONSEILLERS EN PLANIFICATION DE L'EDUCATION 2EME GRADE (NOUV.STATUT) | الثانية | NULL | NULL |
| 11110401 | 11 | 1111 | 111104 | INSPECTEUR EN PLANIFICATION DE L'EDUCATION GRADE PRINCIPAL (NOUV.STATUT) | الممتازة | NULL | NULL |
| 11110402 | 11 | 1111 | 111104 | INSPECTEUR EN PLANIFICATION DE L'EDUCATION 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11120101 | 11 | 1112 | 111201 | ATTACHE PEDAGOGIQUE 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11120102 | 11 | 1112 | 111201 | ATTACHE PEDAGOGIQUE 2EME GRADE (NOUV.STATUT) | الثانية | NULL | NULL |
| 11120103 | 11 | 1112 | 111201 | ATTACHE PEDAGOGIQUE 3EME GRADE (NOUV.STATUT) | الثالثة | NULL | NULL |
| 11120201 | 11 | 1112 | 111202 | ATTACHE D'ECONOMIE ET D'ADMINISTRATION 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11120202 | 11 | 1112 | 111202 | ATTACHE D'ECONOMIE ET D'ADMINISTRATION 2EME GRADE (NOUV.STATUT) | الثانية | NULL | NULL |
| 11120203 | 11 | 1112 | 111202 | ATTACHE D'ECONOMIE ET D'ADMINISTRATION 3EME GRADE (NOUV.STATUT) | الثالثة | NULL | NULL |
| 11120301 | 11 | 1112 | 111203 | ATTACHE SOCIAL 1ER GRADE (NOUV.STATUT) | الأولى | NULL | NULL |
| 11120302 | 11 | 1112 | 111203 | ATTACHE SOCIAL 2EME GRADE (NOUV.STATUT) | الثانية | NULL | NULL |
| 11120303 | 11 | 1112 | 111203 | ATTACHE SOCIAL 3EME GRADE (NOUV.STATUT) | الثالثة | NULL | NULL |
| 11120401 | 11 | 1112 | 111204 | ADMINISTRATEUR PEDAGOGIQUE GRADE PRINCIPAL | الممتازة | NULL | NULL |
| 11120402 | 11 | 1112 | 111204 | ADMINISTRATEUR PEDAGOGIQUE 1 ER GRADE |  | NULL | NULL |
| 11120403 | 11 | 1112 | 111204 | ADMINISTRATEUR PEDAGOGIQUE 2 EME GRADE |  | NULL | NULL |
| 13030102 | 13 | 1303 | 130301 | Corps de l'inspection generale des Finances |  | 0 | NULL |
| 13030103 | 13 | 1303 | 130301 | Corps de l'inspection generale des Finances |  | 0 | NULL |
| 98000101 | 98 | 9800 | 980001 | ADMINISTRATEUR PRINCIPAL |  | NULL | NULL |
| 98000102 | 98 | 9800 | 980001 | ADMINISTRATEUR |  | NULL | NULL |
| 98000201 | 98 | 9800 | 980002 | ADMINISTRATEUR ADJOINT |  | NULL | NULL |
| 98000301 | 98 | 9800 | 980003 | REDACTEUR PRINCIPAL |  | NULL | NULL |
| 98000302 | 98 | 9800 | 980003 | REDACTEUR |  | NULL | NULL |
| 98000401 | 98 | 9800 | 980004 | SECRETAIRE PRINCIPAL |  | NULL | NULL |
| 98000402 | 98 | 9800 | 980004 | SECRETAIRE |  | NULL | NULL |
| 98000499 | 98 | 9800 | 980004 | SECRETAIRE  PRINCIPAL- ECHELLE  7 |  | 7 | NULL |
| 98000501 | 98 | 9800 | 980005 | AGENT D'EXECUTION PRINCIPAL |  | NULL | NULL |
| 98000502 | 98 | 9800 | 980005 | AGENT D'EXECUTION |  | NULL | NULL |
| 98000601 | 98 | 9800 | 980006 | AGENT DE SERVICE PRINCIPAL |  | NULL | NULL |
| 98000602 | 98 | 9800 | 980006 | AGENT DE SERVICE |  | NULL | NULL |
| 98010101 | 98 | 9801 | 980101 | AGENT PUBLIC HORS CATEGORIE |  | NULL | NULL |
| 98010102 | 98 | 9801 | 980101 | AGENT PUBLIC DE 1ERE CATEGORIE |  | NULL | NULL |
| 98010103 | 98 | 9801 | 980101 | AGENT PUBLIC DE 2EME CATEGORIE |  | NULL | NULL |
| 98010104 | 98 | 9801 | 980101 | AGENT PUBLIC DE 3EME CATEGORIE |  | NULL | NULL |
| 98010105 | 98 | 9801 | 980101 | AGENT PUBLIC DE 4EME CATEGORIE |  | NULL | NULL |
| 98010106 | 98 | 9801 | 980101 | AGENT PUBLIC HORS CATEGORIE PRINCIPAL |  | NULL | NULL |
| 98020101 | 98 | 9802 | 980201 | CHEF D'ATELIER |  | NULL | NULL |
| 98020102 | 98 | 9802 | 980201 | CHEF D'ATELIER PRINCIPAL |  | 10 | NULL |
| 98020201 | 98 | 9802 | 980202 | CONTREMAITRE |  | NULL | NULL |
| 98020202 | 98 | 9802 | 980202 | AGENT DE MAITRISE |  | NULL | NULL |
| 98020301 | 98 | 9802 | 980203 | AGENT SPECIALISE |  | NULL | NULL |
| 98020401 | 98 | 9802 | 980204 | AIDE IMPRIMEUR |  | NULL | NULL |
| 98020501 | 98 | 9802 | 980205 | AGENT DE MANUTENTION |  | NULL | NULL |
| 98029901 | 98 | 9802 | 980299 | CHEF D ATELIER- ECHELLE 8 -IMPRIMERIE- |  | 8 | NULL |
| 98029902 | 98 | 9802 | 980299 | AGENT PRINCIPAL DE MAITRISE-ECHELLE 7 -IMPRIMERIE |  | 7 | NULL |
| 98029903 | 98 | 9802 | 980299 | AGENT DE MAITRISE-ECHELLE 6 -IMPRIMERIE |  | 6 | NULL |
| 98029904 | 98 | 9802 | 980299 | AGENT SPECIALISE -ECHELLE E 5 -IMPRIMERIE |  | 5 | NULL |
| 99009901 | 99 | 9900 | 990099 | CARTOGRAPHE PRINCIPAL |  | 9 | NULL |
| 99010101 | 99 | 9901 | 990101 | EMPLOI SUPERIEUR D'INGENIEUR GENERAL |  | NULL | NULL |
| 99010199 | 99 | 9901 | 990101 | INGENIEUR GENERAL AS |  | 0 | NULL |
| 99010201 | 99 | 9901 | 990102 | INGENIEUR EN CHEF |  | NULL | NULL |
| 99010301 | 99 | 9901 | 990103 | INGENIEUR D'ETAT GRADE PRINCIPAL | الممتازة | NULL | NULL |
| 99010302 | 99 | 9901 | 990103 | INGENIEUR D'ETAT 1ER GRADE | الأولى | NULL | NULL |
| 99010399 | 99 | 9901 | 990103 | INGENIEUR D ETAT - ECHELLE 11 |  | 11 | NULL |
| 99010401 | 99 | 9901 | 990104 | INGENIEUR D'APPLICATION GRADE PRINCIPAL | الممتازة | NULL | NULL |
| 99010402 | 99 | 9901 | 990104 | INGENIEUR D'APPLICATION 1ER GRADE | الأولى | NULL | NULL |
| 99010499 | 99 | 9901 | 990104 | INGENIEUR D APPLICATION - ECHELLE 10 |  | 10 | NULL |
| 99010501 | 99 | 9901 | 990105 | EMPLOI SUPERIEUR D'ARCHITECTE GENERAL |  | NULL | NULL |
| 99010601 | 99 | 9901 | 990106 | ARCHITECTE EN CHEF |  | NULL | NULL |
| 99010701 | 99 | 9901 | 990107 | ARCHITECTE GRADE PRINCIPAL | الممتازة | NULL | NULL |
| 99010702 | 99 | 9901 | 990107 | ARCHITECTE PREMIER GRADE |  | NULL | NULL |
| 99010799 | 99 | 9901 | 990107 | ARCHITECTE - ECHELLE 11 |  | 11 | NULL |
| 99020101 | 99 | 9902 | 990201 | EMPLOI SUPERIEUR D'ANALYSTE CONCEPTEUR GENERAL |  | NULL | NULL |
| 99020102 | 99 | 9902 | 990201 | ANALYSTE CONCEPTEUR PRINCIPAL |  | NULL | NULL |
| 99020103 | 99 | 9902 | 990201 | ANALYSTE CONCEPTEUR |  | NULL | NULL |
| 99020201 | 99 | 9902 | 990202 | ANALYSTE |  | NULL | NULL |
| 99020301 | 99 | 9902 | 990203 | PROGRAMMEUR PRINCIPAL |  | NULL | NULL |
| 99020302 | 99 | 9902 | 990203 | PROGRAMMEUR |  | NULL | NULL |
| 99020303 | 99 | 9902 | 990203 | PROGRAMMEUR ANALYSTE |  | NULL | NULL |
| 99020401 | 99 | 9902 | 990204 | MONITEUR |  | NULL | NULL |
| 99020501 | 99 | 9902 | 990205 | OPERATEUR PRINCIPAL |  | NULL | NULL |
| 99020502 | 99 | 9902 | 990205 | OPERATEUR |  | NULL | NULL |
| 99030101 | 99 | 9903 | 990301 | INFORMATISTE PRINCIPAL |  | NULL | NULL |
| 99030102 | 99 | 9903 | 990301 | INFORMATISTE SPECIALISE |  | NULL | NULL |
| 99030103 | 99 | 9903 | 990301 | INFORMATISTE |  | NULL | NULL |
| 99040001 | 99 | 9904 | 990400 | TECHNICIEN PRINCIPAL |  | NULL | NULL |
| 99040002 | 99 | 9904 | 990400 | Grade2 | الثانية | NULL | NULL |
| 99040003 | 99 | 9904 | 990400 | Grade1 | الأولى | NULL | NULL |
| 99040004 | 99 | 9904 | 990400 | ADJOINT TECHNIQUE SPECIALISE (EN VOIE D'EXTINCTION) |  | NULL | NULL |
| 99040005 | 99 | 9904 | 990400 | ADJOINT TECHNIQUE (EN VOIE D'EXTINCTION) |  | NULL | NULL |
| 99040006 | 99 | 9904 | 990400 | TECHNICIEN DE 1ER GRADE | الأولى | NULL | NULL |
| 99040007 | 99 | 9904 | 990400 | TECHNICIEN DE 2EME GRADE | الثانية | NULL | NULL |
| 99040008 | 99 | 9904 | 990400 | TECHNICIEN DE 3EME GRADE | الثالثة | NULL | NULL |
| 99040009 | 99 | 9904 | 990400 | TECHNICIEN DE 4EME GRADE | الرابعة | NULL | NULL |
| 99050101 | 99 | 9905 | 990501 | PROFESSEUR DES ETABLISSEMENTS DE FORMATION DES CADRES DU GRADE B |  | NULL | NULL |
| 99050102 | 99 | 9905 | 990501 | PROFESSEUR DES ETABLISSEMENTS DE FORMATION DES CADRES DU GRADE A |  | NULL | NULL |
| 99050199 | 99 | 9905 | 990501 | PROFESSEUR DES E.F.C -( ST DU 01/10/75 ) |  | 0 | NULL |
| 99050201 | 99 | 9905 | 990502 | MAITRE DE CONFERENCE DES ETABLISSEMENTS DE FORMATION DES CADRES |  | NULL | NULL |
| 99050299 | 99 | 9905 | 990502 | MAITRE DE CONFERENCE DES E.F.C. (A.S ) |  | 0 | NULL |
| 99050301 | 99 | 9905 | 990503 | MAITRE ASSISTANT DES ETABLISSEMENTS DE FORMATION DES CADRES DU GRADE C |  | NULL | NULL |
| 99050302 | 99 | 9905 | 990503 | MAITRE ASSISTANT DES ETABLISSEMENTS DE FORMATION DES CADRES DU GRADE B |  | NULL | NULL |
| 99050303 | 99 | 9905 | 990503 | MAITRE ASSISTANT DES ETABLISSEMENTS DE FORMATION DES CADRES DU GRADE A |  | NULL | NULL |
| 99050399 | 99 | 9905 | 990503 | MAITRE-ASSISTANT DES E.F.C. - ECHELLE 11 |  | 11 | NULL |
| 99050401 | 99 | 9905 | 990504 | ASSISTANT DES ETABLISSEMENTS DE FORMATION DES CADRES DU GRADE B |  | NULL | NULL |
| 99050402 | 99 | 9905 | 990504 | ASSISTANT DES ETABLISSEMENTS DE FORMATION DES CADRES A |  | NULL | NULL |
| 99050499 | 99 | 9905 | 990504 | ASSISTANT DES E.F.C.- ECHELLE 10 |  | 10 | NULL |
| 99060101 | 99 | 9906 | 990601 | DIRECTEUR DE CABINET |  | NULL | NULL |
| 99060102 | 99 | 9906 | 990601 | CHEF DE CABINET |  | NULL | NULL |
| 99060103 | 99 | 9906 | 990601 | CONSEILLER TECHNIQUE |  | NULL | NULL |
| 99060104 | 99 | 9906 | 990601 | ATTACHE DE CABINET |  | NULL | NULL |
| 99060105 | 99 | 9906 | 990601 | CHARGE DE MISSION |  | NULL | NULL |
| 99060106 | 99 | 9906 | 990601 | CHEF DE SECRETARIAT PARTICULIER |  | NULL | NULL |
| 99060107 | 99 | 9906 | 990601 | CONSEILLER JURIDIQUE |  | NULL | NULL |
| 99060108 | 99 | 9906 | 990601 | CONSEILLER AUX AFFAIRES PARLEMENTAIRES |  | NULL | NULL |
| 99060109 | 99 | 9906 | 990601 | CONSEILLER A LA COMMUNICATION |  | NULL | NULL |
| 99060110 | 99 | 9906 | 990601 | ATTACHE DE PRESSE |  | NULL | NULL |
| 99060201 | 99 | 9906 | 990602 | SECRETAIRE PRINCIPAL |  | NULL | NULL |
| 99060202 | 99 | 9906 | 990602 | SECRETAIRE |  | NULL | NULL |
| 99060203 | 99 | 9906 | 990602 | AGENT D'EXECUTION |  | NULL | NULL |
| 99060204 | 99 | 9906 | 990602 | AGENT PUBLIC DE 3EME CATEGORIE |  | NULL | NULL |
| 99060205 | 99 | 9906 | 990602 | AGENT DE SERVICE |  | NULL | NULL |
| 99060301 | 99 | 9906 | 990603 | AGENT PUBLIC DE 1ER CATEGORIE |  | NULL | NULL |
| 99060302 | 99 | 9906 | 990603 | AGENT PUBLIC DE 2EME CATEGORIE |  | NULL | NULL |
| 99060303 | 99 | 9906 | 990603 | AGENT PUBLIC DE 4EME CATEGORIE |  | NULL | NULL |
| 99070101 | 99 | 9907 | 990701 | CIVILISTE (ECHELLE 11) |  | NULL | NULL |
| 99070102 | 99 | 9907 | 990701 | CIVILISTE (ECHELLE 10) |  | NULL | NULL |
| 99070103 | 99 | 9907 | 990701 | CIVILISTE (ECHELLE 8) |  | NULL | NULL |
| 99070201 | 99 | 9907 | 990702 | AGENTS CONTRAT |  | NULL | NULL |
| 99070299 | 99 | 9907 | 990702 | GRADE AVANT 01/04/1967 |  | 0 | NULL |
| 99080101 | 99 | 9908 | 990801 | AGENT PERMANENT |  | NULL | NULL |
| 99080102 | 99 | 9908 | 990801 | AGENT PERMANENT PERSONNEL TECHNIQUE ET DE MAITRISE |  | NULL | NULL |
| 99080103 | 99 | 9908 | 990801 | PERSONNEL OUVRIER PERMANENT |  | NULL | NULL |
| 99090101 | 99 | 9909 | 990901 | INSPECTEUR DE PREMIER GRADE |  | NULL | NULL |
| 99090102 | 99 | 9909 | 990901 | INSPECTEUR DE DEUXIEME GRADE |  | NULL | NULL |
| 99090103 | 99 | 9909 | 990901 | INSPECTEUR DE TROISIEME GRADE |  | NULL | NULL |
| 99090201 | 99 | 9909 | 990902 | CONSEILLER EN ORIENTATION ET EN PLANIFICATION PROFESSIONNELLE |  | NULL | NULL |
| 99090301 | 99 | 9909 | 990903 | PROFESSEUR DU PREMIER GRADE |  | NULL | NULL |
| 99090302 | 99 | 9909 | 990903 | PROFESSEUR DU DEUXIEME GRADE |  | NULL | NULL |
| 99090303 | 99 | 9909 | 990903 | PROFESSEUR DU TROISIEME GRADE |  | NULL | NULL |
| 99090401 | 99 | 9909 | 990904 | CHEF DE TRAVAUX DE PREMIER GRADE |  | NULL | NULL |
| 99090402 | 99 | 9909 | 990904 | CHEF DE TRAVAUX DE DEUXIEME GRADE |  | NULL | NULL |
| 99090403 | 99 | 9909 | 990904 | CHEF DE TRAVAUX DE TROISIEME GRADE |  | NULL | NULL |
| 99100101 | 99 | 9910 | 991001 | PROF.DE L'ENS.SUP.GRADE C (F_C.NOUV.STATUT) |  | NULL | NULL |
| 99100102 | 99 | 9910 | 991001 | PROF.DE L'ENS.SUP.GRADE B (F_C.NOUV.STATUT) |  | NULL | NULL |
| 99100103 | 99 | 9910 | 991001 | PRO. DE L'ENS.SUP.GRADE A (F_C.NOUV.STATUT) |  | NULL | NULL |
| 99100201 | 99 | 9910 | 991002 | PROFESSEUR HABILITE GRADE C (F_C.NOUV.STATUT) |  | NULL | NULL |
| 99100202 | 99 | 9910 | 991002 | PROFESSEUR HABILITE GRADE B (F_C.NOUV.STATUT) |  | NULL | NULL |
| 99100203 | 99 | 9910 | 991002 | PROFESSEUR HABILITE GRADE A (F_C.NOUV.STATUT) |  | NULL | NULL |
| 99100301 | 99 | 9910 | 991003 | PROFESSEUR ASSISTANT GRADE D (F_C.NOUV.STATUT) |  | NULL | NULL |
| 99100302 | 99 | 9910 | 991003 | PROFESSEUR ASSISTANT GRADE C (F_C.NOUV.STATUT) |  | NULL | NULL |
| 99100303 | 99 | 9910 | 991003 | PROFESSEUR ASSISTANT GRADE B (F_C.NOUV.STATUT) |  | NULL | NULL |
| 99100304 | 99 | 9910 | 991003 | PROFESSEUR ASSISTANT GRADE A (F_C.NOUV.STATUT) |  | NULL | NULL |
| 99110101 | 99 | 9911 | 991101 | MEDECIN HORS GRADE(NOUV.STATUT) |  | NULL | NULL |
| 99110102 | 99 | 9911 | 991101 | MEDECIN GRADE EXCEPTIONNEL(NOUV.STATUT) |  | NULL | NULL |
| 99110103 | 99 | 9911 | 991101 | MEDECIN GRADE PRINCIPAL(NOUV.STATUT) | الممتازة | NULL | NULL |
| 99110104 | 99 | 9911 | 991101 | MEDECIN PREMIER GRADE(NOUV.STATUT) |  | NULL | NULL |
| 99110201 | 99 | 9911 | 991102 | PHARMACIEN HORS GRADE(NOUV.STATUT) |  | NULL | NULL |
| 99110202 | 99 | 9911 | 991102 | PHARMACIEN GRADE EXCEPTIONNEL(NOUV.STATUT) |  | NULL | NULL |
| 99110203 | 99 | 9911 | 991102 | PHARMACIEN GRADE PRINCIPAL(NOUV.STATUT) | الممتازة | NULL | NULL |
| 99110204 | 99 | 9911 | 991102 | PHARMACIEN PREMIER GRADE(NOUV.STATUT) |  | NULL | NULL |
| 99110301 | 99 | 9911 | 991103 | CHIRURGIEN DENTISTE HORS GRADE(NOUV.STATUT) |  | NULL | NULL |
| 99110302 | 99 | 9911 | 991103 | CHIRURGIEN DENTISTE GRADE EXCEPTIONNEL(NOUV.STATUT) |  | NULL | NULL |
| 99110303 | 99 | 9911 | 991103 | CHIRURGIEN DENTISTE GRADE PRINCIPAL(NOUV.STATUT) | الممتازة | NULL | NULL |
| 99110304 | 99 | 9911 | 991103 | CHIRURGIEN DENTISTE PREMIER GRADE(NOUV.STATUT) |  | NULL | NULL |
| 99120101 | 99 | 9912 | 991201 | MEDECIN VETERINAIRE HORS GRADE |  | NULL | NULL |
| 99120102 | 99 | 9912 | 991201 | MEDECIN VETERINAIRE GRADE EXCEPTIONNEL |  | NULL | NULL |
| 99120103 | 99 | 9912 | 991201 | MEDECIN VETERINAIRE GRADE PRINCIPAL | الممتازة | NULL | NULL |
| 99120104 | 99 | 9912 | 991201 | MEDECIN VETERINAIRE PREMIER GRADE |  | NULL | NULL |
| 99130101 | 99 | 9913 | 991301 | Emploi supérieur d'administrateur général |  | 0 | NULL |
| 99130201 | 99 | 9913 | 991302 | ADMINISTRATEUR DE 1ER GRADE | الأولى | 0 | NULL |
| 99130202 | 99 | 9913 | 991302 | ADMINISTRATEUR DE 2EME GRADE | الثانية | 0 | NULL |
| 99130203 | 99 | 9913 | 991302 | ADMINISTRATEUR DE 3EME GRADE | الثالثة | 0 | NULL |
| 99140101 | 99 | 9914 | 991401 | REDACTEUR 1ER GRADE | الأولى | 0 | NULL |
| 99140102 | 99 | 9914 | 991401 | REDACTEUR 2EME GRADE | الثانية | 0 | NULL |
| 99140103 | 99 | 9914 | 991401 | REDACTEUR 3EME GRADE | الثالثة | 0 | NULL |
| 99140104 | 99 | 9914 | 991401 | REDACTEUR 4EME GRADE | الرابعة | 0 | NULL |
| 99150101 | 99 | 9915 | 991501 | ADJOINT TECHNIQUE 1ER GRADE | الأولى | 0 | NULL |
| 99150102 | 99 | 9915 | 991501 | ADJOINT TECHNIQUE 2EME GRADE | الثانية | 0 | NULL |
| 99150103 | 99 | 9915 | 991501 | ADJOINT TECHNIQUE 3EME GRADE | الثالثة | 0 | NULL |
| 99150104 | 99 | 9915 | 991501 | ADJOINT TECHNIQUE 4EME GRADE | الرابعة | 0 | NULL |
| 99160101 | 99 | 9916 | 991601 | ADJOINT ADMINISTRATIF 1ER GRADE | الأولى | 0 | NULL |
| 99160102 | 99 | 9916 | 991601 | ADJOINT ADMINISTRATIF 2EME GRADE | الثانية | 0 | NULL |
| 99160103 | 99 | 9916 | 991601 | ADJOINT ADMINISTRATIF 3EME GRADE | الثالثة | 0 | NULL |
| 99160104 | 99 | 9916 | 991601 | ADJOINT ADMINISTRATIF 4EME GRADE | الرابعة | 0 | NULL |
| 99170101 | 99 | 9917 | 991701 | EMPLOI SUPERIEUR D'INGENIEUR GENERAL (NOUVEAU STATUT) |  | 0 | NULL |
| 99170201 | 99 | 9917 | 991702 | INGENIEUR EN CHEF GRADE PRINCIPAL | الممتازة | 0 | NULL |
| 99170202 | 99 | 9917 | 991702 | INGENIEUR EN CHEF 1er GRADE |  | 0 | NULL |
| 99170301 | 99 | 9917 | 991703 | INGENIEUR D'ETAT GRADE PRINCIPAL (NOUVEAU STATUT) | الممتازة | 0 | NULL |
| 99170302 | 99 | 9917 | 991703 | INGENIEUR D'ETAT 1ER GRADE (NOUVEAU STATUT) | الأولى | 0 | NULL |
| 99170401 | 99 | 9917 | 991704 | EMPLOI SUPERIEUR D'ARCHITECTE GENERAL (NOUVEAU STATUT) |  | 0 | NULL |
| 99170501 | 99 | 9917 | 991705 | ARCHITECTE EN CHEF GRADE PRINCIPAL | الممتازة | 0 | NULL |
| 99170502 | 99 | 9917 | 991705 | ARCHITECTE EN CHEF 1er GRADE |  | 0 | NULL |
| 99170601 | 99 | 9917 | 991706 | ARCHITECTE GRADE PRINCIPAL | الممتازة | 0 | NULL |
| 99170602 | 99 | 9917 | 991706 | ARCHITECTE PREMIER GRADE |  | 0 | NULL |
| 99990001 | 99 | 9999 | 999900 | PREPARAT. ATELIER-LABO. 1ER GRADE | الأولى | 10 | NULL |
| 99990002 | 99 | 9999 | 999900 | PREPARAT. ATELIER-LABO. 2EME GRADE | الثانية | 9 | NULL |
| 99990003 | 99 | 9999 | 999900 | PREPARAT. ATELIER-LABO. 3EME GRADE | الثالثة | 8 | NULL |
| 99990004 | 99 | 9999 | 999900 | PREPARAT. ATELIER-LABO. 4EME GRADE | الرابعة | 7 | NULL |
| 99990005 | 99 | 9999 | 999900 | DOCUMENTALISTE 2EME GRADE | الثانية | 7 | NULL |
| 99990006 | 99 | 9999 | 999900 | DOCUMENTALISTE 1ER GRADE | الأولى | 8 | NULL |
| 99990007 | 99 | 9999 | 999900 | DOCUMENTALISTE GRADE PRINCIPAL | الممتازة | 9 | NULL |
| 99990008 | 99 | 9999 | 999900 | ECONOME |  | 8 | NULL |
| 99990009 | 99 | 9999 | 999900 | ECONOME PRINCIPAL |  | 9 | NULL |
| 99990010 | 99 | 9999 | 999900 | INTENDANT |  | 10 | NULL |
| 99990011 | 99 | 9999 | 999900 | INSPECTEUR DES SERVICES ECONOMIQUES (NON MEN) |  | 11 | NULL |
| 99990012 | 99 | 9999 | 999900 | INSP. DE SERVICE ECONOM. PPL |  | 0 | NULL |
| 99990013 | 99 | 9999 | 999900 | CONSERVATEUR MAGASIN 3EME GRADE | الثالثة | 8 | NULL |
| 99990014 | 99 | 9999 | 999900 | CONSERVATEUR MAGASIN 2EME GRADE | الثانية | 9 | NULL |
| 99990015 | 99 | 9999 | 999900 | CONSERVATEUR MAGASIN 1ER GRADE | الأولى | 10 | NULL |
| 99990016 | 99 | 9999 | 999900 | SURV. EXTER. ET INTER. 4EME  GRADE |  | 7 | NULL |
| 99990017 | 99 | 9999 | 999900 | SURV. EXTER. ET INTER. 3EME  GRADE |  | 8 | NULL |
| 99990018 | 99 | 9999 | 999900 | SURV. EXTER. ET INTER. 2EME  GRADE |  | 9 | NULL |
| 99990019 | 99 | 9999 | 999900 | SURV. EXTER. ET INTER. 1ER GRADE | الأولى | 10 | NULL |
| 99990020 | 99 | 9999 | 999900 | ADJOINT DE SERVICE ECONOMIQUE |  | 0 | NULL |

## R_MOD_ACCES_GRADE — 10 rows

Schema: MODAVGRA Text(255) | DESLMODAV Text(255) | DESLMODAV_la Text(255)

| MODAVGRA | DESLMODAV | DESLMODAV_la |
|---|---|---|
| 0 | Néant | لاشئ |
| 1 | Sur titre | Sur titre |
| 12 | Promotion 15/9 | Promotion 15/9 |
| 2 | Concours | المباراة |
| 3 | Au choix | الاختيار |
| 4 | Examen | الامتحان |
| 5 | Intégration | الادماج |
| 6 | Titularisation d'un permanent | Titularisation d'un permanent |
| 7 | Promotion Interne du Men | الترقية الداخلية |
| 9 | Promotion Exceptionnelle | الترقية الاستثنائية |

## R_MODEAFFE — 20 rows

Schema: CD_MODAFFE Text(255) | LL_MODEAFFE Text(255) | la_MODEAFFE Text(255)

| CD_MODAFFE | LL_MODEAFFE | la_MODEAFFE |
|---|---|---|
| 01 | RECRUTEMENT DIRECT | توظيف مباشر |
| 02 | SORTIE DU C.F.INSPECTEURS | التخرج من مركز التفتيش |
| 03 | SORTIE DE L'ENS | التخرج من ENS |
| 05 | SORTIE DU C.F.I | التخرج من CFI |
| 06 | SORTIE DU C.P.R | التخرج من CPR |
| 07 | SORTIE DU CYCLE D'AGREGATION | التخرج من سلك التبريز |
| 08 | SORTIE DU C.O.P.E | التخرج من COPE |
| 10 | MOUVEMENT NATIONAL | الحركة الوطنية |
| 11 | MOUVEMENT REGIONAL | الحركة الجهوية |
| 12 | MOUVEMENT PROVINCIAL | الحركة الإقليمية |
| 13 | MUTATION  POUR NECESSITE DE SERVICE | انتقال من أجل المصلحة |
| 14 | REPRISE APRES MALADIE LONGUE DUREE | إستئناف بعد رخصة مرضية طويلة الأمد |
| 15 | REPRISE APRES MALADIE MOYENNE DUREE | إستئناف بعد رخصة مرضية متوسطة الأمد |
| 16 | REPRISE APRES MALADIE COURTE DUREE | إستئناف بعد رخصة مرضية قصيرة الأمد |
| 17 | CHARGE DE FONCTION  PROVISOIRE | تكليف مؤقت |
| 18 | FIN - DETACHEMENT | إستئناف بعد الإلحاق |
| 19 | FIN - MISE EN DISPONIBILITE | إستئناف بعد وضع رهن الإشارة |
| 20 | REAFFECTATION - DECHARGE DE FONCTION | إعادة التعيين |
| 21 | REPRISE - SANCTION DISCIPLINAIRE | إستئناف بعد عقوبة تأديبية |
| 22 | MUTATION SUR DEMANDE | NULL |

## R_NATION — 54 rows

Schema: CD_NATION Text(255) | LL_NATION Text(255) | LA_NATION Text(255)

| CD_NATION | LL_NATION | LA_NATION |
|---|---|---|
| 100 | Française | FRANCE |
| 118 | Bosnie-Herzegovine | BOSNIE-HER |
| 124 | Turque | TURQUIE |
| 125 | Albanie | ALBANIE |
| 127 | Italienne | ITALIE |
| 131 | Belge | BELGIQUE |
| 132 | Anglaise | ROYAUME-UN |
| 133 | Gibraltar | GIBRALTAR |
| 134 | Espagnole | ESPAGNE |
| 135 | Holandaise | PAYS-BAS |
| 139 | Portugaise | PORTUGAL |
| 140 | Suisse | SUISSE |
| 142 | Allemande | RFA |
| 149 | Kazakhstanienne | KAZAKHSTAN |
| 152 | Ouzbekistanienne | OUZBEKISTA |
| 201 | Saoudienne | ARABIE SAO |
| 202 | Yemenaise | YEMEN |
| 203 | Iraqienne | IRAQ |
| 204 | Iranienne | IRAN |
| 205 | Libanaise | LIBAN |
| 206 | Syrienne | SYRIE |
| 212 | Afghanistanaise | AFGHANISTA |
| 213 | Pakistanaise | PAKISTAN |
| 222 | Jordanienne | JORDANIE |
| 223 | Indou | INDE |
| 227 | Malisienne | MALISIE |
| 231 | Indonesienne | INDONESIE |
| 240 | Koweitienne | KOWEIT |
| 246 | Bangladesh | BANGLADESH |
| 247 | Emaratienne | EMARATS-AU |
| 248 | Qatarienne | QATAR |
| 249 | Bahrein | BAHREIN |
| 250 | Omanaise | OMAN |
| 261 | Palestinienne | PALESTINE |
| 301 | Egyptienne | EGYPTE |
| 315 | Ethiopienne | ETHIOPIE |
| 316 | Libyienne | LIBYE |
| 317 | Erytherienne | ERYTHEREE |
| 318 | Somalienne | SOMALIE |
| 326 | Ivoirienne | COTE D'IVO |
| 328 | Gabonaise | GABON |
| 330 | Guinienne | GUINEE |
| 336 | Mauritanienne | MAURITANIE |
| 337 | Niger | NIGER |
| 338 | Nigeria | NIGERIA |
| 341 | Sénégalaise | SENEGAL |
| 343 | Soudanaise | SOUDAN |
| 344 | Tchadienne | TCHAD |
| 350 | Marocaine | MAROC |
| 351 | Tunisienne | TUNISIE |
| 352 | Algerienne | ALGERIE |
| 399 | Djiboutienne | DJIBOUTI |
| 401 | Canadienne | CANADA |
| 999 | Autre | AUTRE |

## R_NIVEAUENS — 41 rows

Schema: CD_NIVENS Text(255) | CD_CYCLE Text(255) | LC_NIVENS Text(255) | LL_NIVENS Text(255) | cycle Text(255) | la_nivens Text(255)

| CD_NIVENS | CD_CYCLE | LC_NIVENS | LL_NIVENS | cycle | la_nivens |
|---|---|---|---|---|---|
| 001 | 00 | NULL | Préscolaire | NULL | التعليم الأولي |
| 101 | 10 | NULL | 1°Année primaire | NULL | السنة الأولى إبتدائي |
| 102 | 10 | NULL | 2°Année primaire | NULL | السنة الثانية إبتدائي |
| 103 | 10 | NULL | 3°Année primaire | NULL | السنة الثالثة إبتدائي |
| 104 | 10 | NULL | 4°Année primaire | NULL | السنة الرابعة إبتدائي |
| 105 | 10 | NULL | 5°Année primaire | NULL | السنة الخامسة إبتدائي |
| 106 | 10 | NULL | 6°Année primaire | NULL | السنة السادسة إبتدائي |
| 2A1 | 2A | NULL | 1°Année collégial | NULL | السنة الأولى إعدادي |
| 2A2 | 2A | NULL | 2°Année collégial | NULL | السنة الثانية إعدادي |
| 2A3 | 2A | NULL | 3°Année collégial | NULL | السنة الثالثة إعدادي |
| 3A1 | 3A | NULL | Tronc commun Qualifiant | NULL | الجذع المشترك تأهيلي |
| 3A2 | 3A | NULL | 1°Année bac | NULL | السنة الأولى باك |
| 3A3 | 3A | NULL | 2°Année bac | NULL | السنة الثانية باك |
| 4A1 | 4A | NULL | 1°Année Classes préparatoires | NULL | السنة الأولى أقسام تحضيرية |
| 4A2 | 4A | NULL | 2°Année Classes préparatoires | NULL | السنة الثانية أقسام تحضيرية |
| 4B1 | 4B | NULL | 1°Année BTS | NULL | السنة الأولى BTS |
| 4B2 | 4B | NULL | 2°Année BTS | NULL | السنة الثانية BTS |
| 5A1 | 5A | NULL | 1°Année CFI | NULL | NULL |
| 5A2 | 5A | NULL | 2°Année CFI | NULL | NULL |
| 5B1 | 5B | NULL | 1°Année CPR | NULL | NULL |
| 5B2 | 5B | NULL | 2°Année CPR | NULL | NULL |
| 5C1 | 5C | NULL | 1°Année ENS/ENSET | NULL | NULL |
| 5C2 | 5C | NULL | 2°Année ENS/ENSET | NULL | NULL |
| 5C3 | 5C | NULL | 3°Année ENS/ENSET | NULL | NULL |
| 5C4 | 5C | NULL | 4°Année ENS/ENSET | NULL | NULL |
| 5C5 | 5C | NULL | 1°Année Agrégation | NULL | NULL |
| 5C6 | 5C | NULL | 2°Année Agrégation | NULL | NULL |
| 5D1 | 5D | NULL | Tronc commun planif./Orient. | NULL | NULL |
| 5D2 | 5D | NULL | 2°Année conseillers en planifIcation | NULL | NULL |
| 5D3 | 5D | NULL | 2°Année  conseillers en orientation | NULL | NULL |
| 5D4 | 5D | NULL | 1°Année inspecteurs planif. | NULL | NULL |
| 5D5 | 5D | NULL | 2°Année inspecteurs planif. | NULL | NULL |
| 5D6 | 5D | NULL | 1°Année inspecteurs orient. | NULL | NULL |
| 5D7 | 5D | NULL | 2°Année inspecteurs orient. | NULL | NULL |
| 5E1 | 5E | NULL | 1°Année inspecteurs pédag.primaire | NULL | NULL |
| 5E2 | 5E | NULL | 2°Année inspecteurs pédag.primaire | NULL | NULL |
| 5E3 | 5E | NULL | 1°Année inspecteurs pédag.collégial | NULL | NULL |
| 5E4 | 5E | NULL | 2°Année inspecteurs pédag.collégial | NULL | NULL |
| 5E5 | 5E | NULL | 1°Année inspecteurs pédag.qualifiant | NULL | NULL |
| 5E6 | 5E | NULL | 2°Année inspecteurs pédag.qualifiant | NULL | NULL |
| 999 | 99 | NULL | Classes à besoin spécifique | NULL | NULL |

## R_Position — 32 rows

Schema: CD_Position Text(255) | LL_POSITION Text(255) | LA_POSITION Text(255)

| CD_Position | LL_POSITION | LA_POSITION |
|---|---|---|
| 10 | En activité | نشيط |
| 11 | Mis à la disposition - parti politique | متفرغ - حزب سياسي |
| 12 | Mis à la disposition - syndicat | متفرغ - نقابة |
| 13 | Mis à la disposition | متفرغ |
| 14 | Mis à la disposition - autre instance | متفرغ - أخر |
| 15 | Congé courte durée | رخصة قصيرة الأمد |
| 16 | Congé moyenne durée | رخصة متوسطة الأمد |
| 17 | Congé longue durée | رخصة طويلة الأمد |
| 18 | Congé Administratif | رخصة إدارية |
| 19 | Congé de Maternité | رخصة ولادة |
| 20 | Détaché dans le secteur privé | ملحق بالقطاع الخاص |
| 21 | Détaché dans un autre département ministériel |  |
| 22 | Détaché dans un organisme international | ملحق بمنظمة دولية |
| 23 | Détaché dans une autre instance | ملحق بمنظمة أخرى |
| 24 | DETACHEMENT AUPRES D'UN OFFICE AVEC PENSION R.G.R | NULL |
| 25 | DETACHEMENT AUPRES D'UN ETAT ETRANGER | NULL |
| 26 | DETACHEMENT POUR MANDAT PUBLIC | NULL |
| 27 | RENOUVELLEMENT DE DETACHEMENT | NULL |
| 30 | Disponibilité | رهن الاشارة |
| 31 | Stage de Formation | فترة تكوين |
| 32 | Stage de formation   au COPE | فترة تكوين في COPE |
| 33 | Stage de formation   au CFIE  | فترة تكوين في CFIE |
| 34 | Stage de formation au CRMEF (ADM.PEDAG.) | فترة تكوين في CRMEF مسلك الادارة التربوية |
| 35 | Formation au cycle d’agrégation au CRMEF | سلك التبريز بالمركز الجهوي لمهن التربية والتكوين |
| 40 | Sous les drapeaux | وضعية الجندية |
| 50 | Sortie de service (Retraite,Révocation) | خروج من الخدمة |
| 51 | Abandon de Poste | ترك الوظيفة |
| 52 | Absence non Justifiée | غياب غير مبرر |
| 53 | Suspension Provisoire | توقيف مؤقت |
| 54 | Décès | NULL |
| 55 | Sortie de service (FIN DETACHEMENT,FIN MIS E.DISP) |  |
| 60 | Issus de province du sud et Inactif | من الأقاليم الجنوبية وغير نشيط |

## R_SERVICE — 8 rows

Schema: CD_SERVICE Long | CD_DIVISION Long | LL_SERVICE Text(255)

| CD_SERVICE | CD_DIVISION | LL_SERVICE |
|---|---|---|
| 1 | 1 | Service11 |
| 2 | 1 | Service12 |
| 3 | 2 | Service21 |
| 4 | 2 | Service22 |
| 5 | 3 | Service32 |
| 6 | 3 | Service31 |
| 7 | 4 | Service41 |
| 8 | 4 | Service42 |

## R_SitFam — 4 rows

Schema: Sit_Fam Text(255) | LL_SitFam Text(255) | la_sitfam Text(255)

| Sit_Fam | LL_SitFam | la_sitfam |
|---|---|---|
| C | Célibataire | عازب/ة |
| D | Divorcé(e) | مطلق/ة |
| M | Marié(e) | متزوج/ة |
| V | Veuf \| veuve | أرمل/ة |

## R_Statut — 9 rows

Schema: CD_Statut Text(255) | LL_STATUT Text(255) | LA_STATUT Text(255)

| CD_Statut | LL_STATUT | LA_STATUT |
|---|---|---|
| 1 | Titulaire | مرسم |
| 2 | Stagiaire | متدرب |
| 3 | Temporaire | مؤقت |
| 4 | Permanent | دائم |
| 5 | Contrat de droit commun | عقد حقوق مشترك |
| 6 | Cooperant | مساند |
| 7 | Civiliste | مدني |
| 8 | Occasionnel | مناسباتي |
| 9 | Fonctionnaire de L'AREF | موظف الأكاديمية |

## R_TABSERV — 54 rows

Schema: CD_TSERVICE Decimal | CD_DISCIP Text(255) | CD_FILIERE Text(255) | CD_NIVENS Text(255) | CD_ACTIVITES Decimal | CD_TYPEENS Text(255) | NBR_HEURE_ENS Decimal | NBR_HEURE_SUP Decimal | NBR_CLASSE Double | NEFSTAT10 Text(255)

| CD_TSERVICE | CD_DISCIP | CD_FILIERE | CD_NIVENS | CD_ACTIVITES | CD_TYPEENS | NBR_HEURE_ENS | NBR_HEURE_SUP | NBR_CLASSE | NEFSTAT10 |
|---|---|---|---|---|---|---|---|---|---|
| 30244966,0000 | 0018 | 1 | 2A1 | 50857,0000 | NULL | 9,0000 | 0,0000 | 3 | 2A31101110 |
| 30244967,0000 | 0018 | 1 | 2A2 | 50857,0000 | NULL | 6,0000 | 0,0000 | 2 | 2A32101110 |
| 30244968,0000 | 0018 | 1 | 2A3 | 50857,0000 | NULL | 6,0000 | 0,0000 | 2 | 2A33101110 |
| 30473062,0000 | 0020 | 1 | 2A2 | 385992,0000 | NULL | 8,0000 | 0,0000 | 4 | 2A32101010 |
| 30473063,0000 | 0020 | 1 | 2A3 | 385992,0000 | NULL | 10,0000 | 0,0000 | 5 | 2A33101010 |
| 30473064,0000 | 0020 | 1 | 2A3 | 385992,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A33101110 |
| 30373130,0000 | 0026 | 1 | 2A3 | 182383,0000 | NULL | 10,0000 | 0,0000 | 5 | 2A33101010 |
| 30373131,0000 | 0026 | 1 | 2A3 | 182383,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A33101110 |
| 30473106,0000 | 0028 | 1 | 2A1 | 527589,0000 | NULL | 6,0000 | 0,0000 | 3 | 2A31101110 |
| 30473107,0000 | 0028 | 1 | 2A2 | 527589,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A32101110 |
| 30473108,0000 | 0028 | 1 | 2A3 | 527589,0000 | NULL | 10,0000 | 0,0000 | 5 | 2A33101010 |
| 30473109,0000 | 0028 | 1 | 2A3 | 527589,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A33101110 |
| 30224099,0000 | 0012 | 1 | 2A1 | 1148352,0000 | NULL | 8,0000 | 0,0000 | 2 | 2A31101010 |
| 30224101,0000 | 0012 | 1 | 2A1 | 1148352,0000 | NULL | 12,0000 | 0,0000 | 3 | 2A31101110 |
| 30318112,0000 | 0033 | 1 | 2A3 | 203862,0000 | NULL | 10,0000 | 0,0000 | 5 | 2A33101010 |
| 30318113,0000 | 0033 | 1 | 2A3 | 203862,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A33101110 |
| 30397342,0000 | 0029 | 1 | 2A1 | 486009,0000 | NULL | 14,0000 | 0,0000 | 7 | 2A31101010 |
| 30397343,0000 | 0029 | 1 | 2A1 | 486009,0000 | NULL | 6,0000 | 0,0000 | 3 | 2A31101110 |
| 30380830,0000 | 0024 | 1 | 2A2 | 976191,0000 | NULL | 8,0000 | 0,0000 | 4 | 2A32101010 |
| 30380831,0000 | 0024 | 1 | 2A3 | 976191,0000 | NULL | 10,0000 | 0,0000 | 5 | 2A33101010 |
| 30380832,0000 | 0024 | 1 | 2A3 | 976191,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A33101110 |
| 30374234,0000 | 0013 | 1 | 2A3 | 182873,0000 | NULL | 10,0000 | 0,0000 | 5 | 2A33101010 |
| 30374235,0000 | 0013 | 1 | 2A3 | 182873,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A33101110 |
| 30482528,0000 | 0026 | 1 | 2A1 | 874747,0000 | NULL | 6,0000 | 0,0000 | 3 | 2A31101010 |
| 30482529,0000 | 0026 | 1 | 2A1 | 874747,0000 | NULL | 6,0000 | 0,0000 | 3 | 2A31101110 |
| 30482530,0000 | 0026 | 1 | 2A2 | 874747,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A32101010 |
| 30483938,0000 | 0011 | 1 | 2A2 | 1140741,0000 | NULL | 16,0000 | 0,0000 | 4 | 2A32101010 |
| 30483939,0000 | 0011 | 1 | 2A2 | 1140741,0000 | NULL | 8,0000 | 0,0000 | 2 | 2A32101110 |
| 30481327,0000 | 0019 | 1 | 2A1 | 1142974,0000 | NULL | 10,0000 | 0,0000 | 2 | 2A31101110 |
| 30481328,0000 | 0019 | 1 | 2A3 | 1142974,0000 | NULL | 10,0000 | 0,0000 | 2 | 2A33101110 |
| 30504774,0000 | 0019 | 1 | 2A3 | 874754,0000 | NULL | 20,0000 | 0,0000 | 4 | 2A33101010 |
| 30510782,0000 | 0012 | 1 | 2A3 | 874764,0000 | NULL | 16,0000 | 0,0000 | 4 | 2A33101010 |
| 30510783,0000 | 0012 | 1 | 2A3 | 874764,0000 | NULL | 8,0000 | 0,0000 | 2 | 2A33101110 |
| 30510769,0000 | 0018 | 1 | 2A1 | 874761,0000 | NULL | 9,0000 | 0,0000 | 3 | 2A31101010 |
| 30510770,0000 | 0018 | 1 | 2A3 | 874761,0000 | NULL | 15,0000 | 0,0000 | 5 | 2A33101010 |
| 30526568,0000 | 0023 | 1 | 2A1 | 976193,0000 | NULL | 8,0000 | 0,0000 | 4 | 2A31101010 |
| 30526569,0000 | 0023 | 1 | 2A1 | 976193,0000 | NULL | 6,0000 | 0,0000 | 3 | 2A31101110 |
| 30526570,0000 | 0023 | 1 | 2A2 | 976193,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A32101010 |
| 30526571,0000 | 0023 | 1 | 2A3 | 976193,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A33101110 |
| 30553301,0000 | 0023 | 1 | 2A1 | 1148358,0000 | NULL | 6,0000 | 0,0000 | 3 | 2A31101010 |
| 30553302,0000 | 0023 | 1 | 2A2 | 1148358,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A32101010 |
| 30553303,0000 | 0023 | 1 | 2A2 | 1148358,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A32101110 |
| 30553304,0000 | 0023 | 1 | 2A3 | 1148358,0000 | NULL | 10,0000 | 0,0000 | 5 | 2A33101010 |
| 30614046,0000 | 0019 | 1 | 2A1 | 1223663,0000 | NULL | 15,0000 | 0,0000 | 3 | 2A31101010 |
| 30614047,0000 | 0019 | 1 | 2A2 | 1223663,0000 | NULL | 8,0000 | 0,0000 | 2 | 2A32101110 |
| 30666669,0000 | 0011 | 1 | 2A1 | 1148359,0000 | NULL | 12,0000 | 0,0000 | 3 | 2A31101010 |
| 30666670,0000 | 0011 | 1 | 2A3 | 1148359,0000 | NULL | 12,0000 | 0,0000 | 3 | 2A33101010 |
| 30654945,0000 | 0024 | 1 | 2A1 | 1223632,0000 | NULL | 14,0000 | 0,0000 | 7 | 2A31101010 |
| 30654946,0000 | 0024 | 1 | 2A1 | 1223632,0000 | NULL | 6,0000 | 0,0000 | 3 | 2A31101110 |
| 30654947,0000 | 0024 | 1 | 2A2 | 1223632,0000 | NULL | 4,0000 | 0,0000 | 2 | 2A32101110 |
| 30667883,0000 | 0030 | 1 | 2A2 | 1117040,0000 | NULL | 6,0000 | 0,0000 | 4 | 2A32101010 |
| 30667884,0000 | 0030 | 1 | 2A2 | 1117040,0000 | NULL | 3,0000 | 0,0000 | 2 | 2A32101110 |
| 30719890,0000 | 0018 | 1 | 2A1 | 1148353,0000 | NULL | 12,0000 | 0,0000 | 4 | 2A31101010 |
| 30719891,0000 | 0018 | 1 | 2A2 | 1148353,0000 | NULL | 12,0000 | 0,0000 | 4 | 2A32101010 |

## R_TABSERV_INSP — 0 rows

Schema: CD_TABSERVINS Decimal | CD_CYCLE Text(255) | CD_DISCIP Text(255) | CD_ACTIVITES Decimal | NBR_DELEGATIONS Long | NBR_RENCONTRES Long | NBRVISITEPRIVE Long | NBRVISITEPUBLIC Long

_Empty table (columns only)._

## R_TYPEENS — 0 rows

Schema: CD_TYPEENS Text(255) | LL_TYPEENS Text(255)

_Empty table (columns only)._

## ACTIVITE — 0 rows

Schema: CD_ACTIVITES Decimal | CD_MODAFFE Text(255) | CD_FONC Text(255) | CD_ETAB Text(255) | PPR Long | CINA Text(255) | CINN Long | CD_SERVICE Long | CD_DIVISION Long | CD_ENTADM Long | CD_CYCLE Text(255) | ACTIV_PRINC YesNo NOT NULL | DT_DEB_EXERCICE DateTime | DT_FIN_EXERCICE DateTime | DATEAFFECT DateTime | DT_AFF_ETAB DateTime | DT_AFF_PROV DateTime | DT_AFF_REG DateTime | DT_AFF_POSTE DateTime | ecole Text(255)

_Empty table (columns only)._

## DATAIDENTIFPERSONNEL — 0 rows

Schema: PPR Long | CINA Text(255) | CINN Long | CD_POSITION Text(255) | CD_NATION Text(255) | CD_DIPS Text(255) | CD_DIPP Text(255) | CD_DISCIP Text(255) | CD_STATUT Text(255) | CD_GRADE Text(255) | MODAVGRA Text(255) | SIT_FAM Text(255) | NOML Text(255) | PRENOML Text(255) | NOMA Text(255) | PRENOMA Text(255) | JOUR_NAIS Long | MOIS_NAIS Long | AN_NAIS Long | LIEU_NAIS Text(255) | GENRE Text(255) | ADRESSE Text(255) | CODE_POSTAL Long | VILLE Text(255) | TEL_FIXE Text(255) | TEL_PORTABLE Text(255) | ADRESSE_ELEC Text(255) | DATE_REC DateTime | DT_TITUL DateTime | ANC_ADM DateTime | ANC_GRADE DateTime | ECHELON Long | DT_ECHELON DateTime | ANC_ECHELON DateTime | DATEAFFIL DateTime | AFFILIE YesNo NOT NULL | VILLEFORM Text(255) | DATE_POSITION DateTime | CD_CADRE Text(255) | DT_DIPSCOL DateTime | DT_DIPPROF DateTime | DT_SITSTAT DateTime | DT_GRADE DateTime | DATE_SITFAM DateTime | DT_CADRE DateTime | AffectationPrincipale YesNo NOT NULL | NumAFFIL Long | NumImma Long | ID_tech Long

_Empty table (columns only)._

