# Port map: dotnet

53 of 163 units have a Rust port; no original changed since it was recorded.

## Ports

| Unit | Crate | In Rust | Kept in the original | Cases | Last diff | Original | Last change |
| --- | --- | --- | --- | ---: | ---: | --- | --- |
| `src/Pencil2.Application/Aliases/` | `rust/aliases-rs` | `NormalizeName`, `StripTitles`, `LevenshteinDistance`, `Similarity`, `LatinSkeleton` | - | 1213 | 1213/1213 | unchanged | none |
| `src/Pencil2.Application/Auth/CycleAccess.cs` | `rust/cycleaccess-rs` | `HasFullCycleAccess`, `AssertCycleAuthorized` | `RequireActorCycle`, `AssertKeepsLastUsableCycle`, `AssertModifiableUser` | 461 | 461/461 | unchanged | none |
| `src/Pencil2.Application/Auth/LockoutPolicy.cs` | `rust/lockoutpolicy-rs` | `IsAttemptRecordExpired`, `NextLockoutDurationMs`, `EvaluateLoginAttempt`, `BuildFailedAttemptUpdate` | - | 572 | 572/572 | unchanged | none |
| `src/Pencil2.Application/Auth/PageAccess.cs` | `rust/pageaccess-rs` | `NormalizePageKey`, `GetEffectivePageRoles`, `CanAccessPage`, `GetAllowedPages` | - | 805 | 805/805 | unchanged | none |
| `src/Pencil2.Application/Auth/RoleCapabilities.cs` | `rust/rolecapabilities-rs` | `CanViewPage` | `RolesForPage`, `CapabilitiesFor`, `HasCapability` | 236 | 236/236 | unchanged | none |
| `src/Pencil2.Application/Auth/Roles.cs` | `rust/roles-rs` | `ResolveRole`, `IsAllowed` | - | 431 | 431/431 | unchanged | none |
| `src/Pencil2.Application/Grades/GradeTeacherCorrection.cs` | `rust/gradeteachercorrection-rs` | `TeacherAuditJson` | `For`, `Validate`, `Fingerprint` | 246 | 246/246 | unchanged | none |
| `src/Pencil2.Application/Grades/StudentAverages.cs` | `rust/studentaverages-rs` | `ComputeSemesterFirstAnnualAverage` | `ComputeTermSubjectAverages`, `ComputeAnnualSubjectAverages`, `ComputeTermAverage`, `ComputeStudentAverages`, `ComputeWeightedGeneralAverage` | 225 | 225/225 | unchanged | none |
| `src/Pencil2.Application/Grades/SubjectAveraging.cs` | `rust/subjectaveraging-rs` | `BaseSubject`, `IsActivity`, `NormalizeSubjectName`, `Lookup` | `GetWeights`, `ComputeSubjectAverage`, `ComputeOfficialSubjectAverage` | 861 | 861/861 | unchanged | none |
| `src/Pencil2.Application/Grading/` | `rust/grading-rs` | `Parse`, `ResolveCode` | - | 485 | 485/485 | unchanged | none |
| `src/Pencil2.Application/ImportCenter/` | `rust/importcenter-rs` | `ExtractCoverage`, `MessageKey`, `ToLatinDigits`, `NormalizeKey`, `FoldArabic`, `NormalizeSchoolName`, `NormalizeSchoolYear`, `CycleLabelAr`, `DetectCycleFromLevelLabel`, `GetStudentTemplate`, `AliasScore`, `MatchesAlias`, `IsOnlyAlias`, `FindHeaderIndex`, `FindHeaderRow`, `MapHeaderPositions`, `ReadInlineValue`, `ReadLabeledValue`, `ExtractMetadata`, `NormalizeLevel`, `NormalizeStatus` | `Find`, `FromResult`, `Text`, `NormalizeStudentCode`, `ParseDateOnly`, `ExcelDateToIso`, `ParseStrictNumber`, `DestinationUnavailableReasonCode`, `DestinationUnavailableMessageKey`, `DestinationUnavailableDetails`, `Decide`, `Evaluate`, `GetTemplate` | 3620 | 3620/3620 | unchanged | none |
| `src/Pencil2.Application/ImportCenter/Fet/ArabicNameSimilarity.cs` | `rust/arabicnamesimilarity-rs` | `Score`, `Compute`, `Normalize`, `JaroWinkler` | - | 952 | 952/952 | unchanged | none |
| `src/Pencil2.Application/ImportCenter/Fet/FetCycleClassifier.cs` | `rust/fetcycleclassifier-rs` | `Classify` | - | 274 | 274/274 | unchanged | none |
| `src/Pencil2.Application/ImportCenter/Fet/FetSectionNames.cs` | `rust/fetsectionnames-rs` | `ExtractBaseClassName` | - | 238 | 238/238 | unchanged | none |
| `src/Pencil2.Application/ImportCenter/Ministry/` | `rust/ministry-rs` | `GetLabels`, `TranslateGrade`, `TranslateCadre`, `TranslateMaritalStatus` | - | 906 | 906/906 | unchanged | none |
| `src/Pencil2.Application/ImportCenter/NotesCc/NotesCcAssessments.cs` | `rust/notesccassessments-rs` | `ResolveMarker`, `ResolveCode`, `HeaderMatches` | - | 693 | 693/693 | unchanged | none |
| `src/Pencil2.Application/ImportCenter/NotesCc/NotesCcCycleExports.cs` | `rust/notescccycle-rs` | `Resolve`, `IsKnownPrefix` | - | 464 | 464/464 | unchanged | none |
| `src/Pencil2.Application/ImportCenter/NotesCc/NotesCcMetadata.cs` | `rust/notesccmetadata-rs` | `IsNotesCc`, `ReadAssessmentColumns`, `ParsePairs` | - | 389 | 389/389 | unchanged | none |
| `src/Pencil2.Application/ImportCenter/NotesCc/NotesCcSemesterExports.cs` | `rust/notesccsemester-rs` | `Resolve` | - | 225 | 225/225 | unchanged | none |
| `src/Pencil2.Application/ImportCenter/NotesCc/NotesCcSubjectResolver.cs` | `rust/notesccsubjectresolver-rs` | `ResolveK5`, `ResolveLabel` | `Resolve` | 459 | 459/459 | unchanged | none |
| `src/Pencil2.Application/ImportCenter/NotesCc/NotesCcYearExports.cs` | `rust/notesccyear-rs` | `Resolve`, `ParseYearId` | - | 466 | 466/466 | unchanged | none |
| `src/Pencil2.Application/Levels/` | `rust/levels-rs` | `InferCycleFromSection`, `InferCycleFromLevel`, `MatchLevelFromSection`, `IsCoarseLevelCode`, `IsCoarseLevelLabel` | `InferEducationPlacement`, `TryMatchSpecificTrack` | 1144 | 1144/1144 | unchanged | none |
| `src/Pencil2.Application/Profile/GuidanceAnalysis.cs` | `rust/guidanceanalysis-rs` | `StreamForSection`, `MatchSubjects`, `Analyze` | - | 530 | 530/530 | unchanged | none |
| `src/Pencil2.Application/Profile/ProfileCorrection.cs` | `rust/profilecorrection-rs` | `FingerprintAbsent`, `GetTabLabel`, `GetFieldLabel` | `For`, `Fingerprint`, `Validate`, `FormatFieldValue` | 700 | 700/700 | unchanged | none |
| `src/Pencil2.Application/SettingsMin/` | `rust/settingsmin-rs` | `StripOptionalDataUriPrefix`, `IsStorable` | `ParseAndValidate`, `Validate`, `Inspect`, `TryDecodeBase64` | 467 | 467/467 | unchanged | none |
| `src/Pencil2.Application/Staff/CsvExporter.cs` | `rust/csvexporter-rs` | `ToBytes` | `EscapeCell`, `BuildRow`, `BuildFile` | 215 | 215/215 | unchanged | none |
| `src/Pencil2.Application/Staff/DailyReportService.cs` | `rust/dailyreportservice-rs` | `FormatCycleLabel` | - | 220 | 220/220 | unchanged | none |
| `src/Pencil2.Application/Staff/Pagination.cs` | `rust/pagination-rs` | `TotalPages`, `ClampPage`, `PageWindow` | `ItemRange` | 428 | 428/428 | unchanged | none |
| `src/Pencil2.Application/Staff/SectionNameNormalizer.cs` | `rust/sectionnamenormalizer-rs` | `Normalize` | - | 224 | 224/224 | unchanged | none |
| `src/Pencil2.Application/Staff/SystemTagCatalog.cs` | `rust/systemtagcatalog-rs` | `Find`, `Label`, `Detail`, `Format`, `Parse` | - | 1119 | 1119/1119 | unchanged | none |
| `src/Pencil2.Application/Staff/TeacherNameSanitizer.cs` | `rust/teachernamesanitizer-rs` | `Sanitize`, `NormalizeLoose` | - | 451 | 451/451 | unchanged | none |
| `src/Pencil2.Application/StageRules/` | `rust/stagerules-rs` | `DetectBranch`, `InferQualifiantLevel`, `MatchFromSection`, `IsCatalogTable`, `Validate` | `CurrentYear`, `HistoricalYearEnd`, `ResolveDate`, `Resolve`, `TryParseDate`, `Parse`, `Build`, `For`, `ResolveCoefficient`, `ResolveExamCount`, `ResolveWeights` | 928 | 928/928 | unchanged | none |
| `src/Pencil2.Application/StageRules/Packages/` | `rust/packages-rs` | `MentionBands`, `CommentBands`, `Grading`, `AbsenceRisk` | `Parse`, `Serialize`, `ContentHash`, `For`, `Build` | 4 | 4/4 | unchanged | none |
| `src/Pencil2.Application/Students/StudentFileCorrection.cs` | `rust/studentfilecorrection-rs` | `FingerprintAbsent` | `For`, `Fingerprint`, `Validate` | 184 | 184/184 | unchanged | none |
| `src/Pencil2.Application/Students/StudentMovementCorrection.cs` | `rust/studentmovementcorrection-rs` | `HashString`, `ComputePairedEvidenceHash` | `For`, `Validate`, `HasMovementChanges`, `HasStudentChanges`, `ComputeTimelineHash`, `ComputeMovementStateHash`, `ComputeStudentStateHash`, `MovementAuditJson` | 448 | 448/448 | unchanged | none |
| `src/Pencil2.Application/Students/StudentValidation.cs` | `rust/studentvalidation-rs` | `RequireSchoolYear`, `NormalizeYear`, `NormalizePagination` | `RequireFields`, `RequireDate`, `OptionalDate`, `BuildPaged`, `NormalizeAliases` | 554 | 554/554 | unchanged | none |
| `src/Pencil2.Application/Teachers/AffiliationCorrection.cs` | `rust/affiliationcorrection-rs` | `FingerprintAbsent` | `For`, `Fingerprint`, `Validate` | 189 | 189/189 | unchanged | none |
| `src/Pencil2.Application/Teachers/AffiliationService.cs` | `rust/affiliationservice-rs` | `ToStoredScopeType` | `Classify` | 215 | 215/215 | unchanged | none |
| `src/Pencil2.Application/Teachers/PprNormalizer.cs` | `rust/pprnormalizer-rs` | `NormalizeOptional`, `Normalize` | - | 427 | 427/427 | unchanged | none |
| `src/Pencil2.Application/Teachers/TeacherCode.cs` | `rust/teachercode-rs` | `TryNormalizeCin` | - | 216 | 216/216 | unchanged | none |
| `src/Pencil2.Application/Teachers/TeacherCorrection.cs` | `rust/teachercorrection-rs` | `CycleScope` | `For` | 204 | 204/204 | unchanged | none |
| `src/Pencil2.Application/Teachers/TeacherFunctionCatalog.cs` | `rust/teacherfunctioncatalog-rs` | `GetDefaultTitle`, `HasCodeChanged` | `ResolveTitle` | 454 | 454/454 | unchanged | none |
| `src/Pencil2.Application/Teachers/TeacherListPaging.cs` | `rust/teacherlistpaging-rs` | `TotalPages`, `ClampPage` | `Slice` | 253 | 253/253 | unchanged | none |
| `src/Pencil2.Application/Teachers/TeacherListPredicates.cs` | `rust/teacherlistpredicates-rs` | `IsMale`, `IsFemale`, `IsTeachingRole`, `SubjectLabel`, `SourceLabel` | `IsSurplus`, `ClassifyGender`, `MatchesText`, `Matches`, `Apply`, `ComputeStats`, `DistinctCadres`, `DistinctSubjects` | 1089 | 1089/1089 | unchanged | none |
| `src/Pencil2.Application/Teachers/TeacherNameKey.cs` | `rust/teachernamekey-rs` | `StripTitlePrefix`, `TokenizeName`, `IsTitleToken`, `BuildNameVariants`, `NormalizeIdentityKey` | - | 1062 | 1062/1062 | unchanged | none |
| `src/Pencil2.Application/Timetable/TeacherKeyResolver.cs` | `rust/teacherkeyresolver-rs` | `ResolveKeys`, `NormalizeName` | - | 311 | 311/311 | unchanged | none |
| `src/Pencil2.Application/Timetable/TimetableCsvChangeReportExporter.cs` | `rust/timetablecsvchangereportexporter-rs` | `EscapeCsvCell`, `StartsWithFormulaTrigger` | `Export`, `ExportBytes`, `ExportAsync`, `ExportToFileAsync` | 443 | 443/443 | unchanged | none |
| `src/Pencil2.Application/Timetable/TimetableDays.cs` | `rust/timetabledays-rs` | `IsKnownDay`, `IsStandardDay`, `NormalizeDay`, `DayIndex` | `TryNormalizeDay`, `ToDayOfWeek`, `FromDayOfWeek` | 882 | 882/882 | unchanged | none |
| `src/Pencil2.Application/Timetable/TimetableMoveLogic.cs` | `rust/timetablemovelogic-rs` | `BuildSlotKey`, `GetConsecutivePeriods`, `HasInternalGap` | - | 512 | 512/512 | unchanged | none |
| `src/Pencil2.Application/Timetable/TimetableSlotNormalizer.cs` | `rust/timetableslotnormalizer-rs` | `IsHalfDaySlotKey` | `TryNormalize`, `Normalize` | 229 | 229/229 | unchanged | none |
| `src/Pencil2.Domain/Grading/SubjectCatalog.cs` | `rust/subjectcatalog-rs` | `IsNonExamSubject`, `ResolveCode`, `GetLabel` | - | 661 | 661/661 | unchanged | none |
| `src/Pencil2.Infrastructure/ImportCenter/Readers/Fet/FetDayMap.cs` | `rust/fetdaymap-rs` | `HasPeriodSuffix`, `GetSlotKey`, `LastHourOfHalfDay` | `MapDays`, `SplitPeriodSuffix`, `GetPeriod` | 647 | 647/647 | unchanged | none |
| `src/Pencil2.Infrastructure/ImportCenter/Readers/MassarAbsenceLayout.cs` | `rust/massarabsencelayout-rs` | `CanRead`, `IsStudentCode`, `ParseArabicMonth`, `ExtractMonthFromFileName`, `ExtractGuidFromFileName`, `CombineNames` | `FindDataSheet`, `DetectLayout`, `IsL1Layout`, `IsL2Layout`, `IsL3OrL4Header`, `HasStudentCodesInColumnD`, `GetCellInt`, `FindMonthBlocks`, `FindL3TotalsColumn`, `ResolveL2TotalColumns`, `ReadRawValue`, `ReadMassarId`, `AreCodesEmpty`, `IsWorkbookFormatException` | 1448 | 1448/1448 | unchanged | none |

## Not ported yet

In the order `analyze` suggests.

| Unit | Status | Lines | Exports | Readiness |
| --- | --- | ---: | ---: | ---: |
| `src/Pencil2.Domain/Councils/` | ready | 69 | 2 | 97 |
| `src/Pencil2.Domain/Grades/` | ready | 56 | 2 | 97 |
| `src/Pencil2.Domain/Teachers/` | ready | 253 | 2 | 78 |
| `src/Pencil2.Domain/Lookups/` | ready | 362 | 4 | 74 |
| `src/Pencil2.App/Common/` | ready | 205 | 6 | 68 |
| `src/Pencil2.UI/Text/` | ready | 546 | 8 | 60 |
| `src/Pencil2.Infrastructure/Auth/` | ready | 107 | 0 | 100 |
| `src/Pencil2.App/ImportCenter/Views/` | ready | 70 | 0 | 97 |
| `src/Pencil2.Application/Exams/` | caution | 134 | 2 | 81 |
| `src/Pencil2.App/Settings/Views/` | ready | 66 | 0 | 95 |
| `src/Pencil2.App/Staff/Views/` | ready | 126 | 0 | 89 |
| `src/Pencil2.Domain/Identity/` | ready | 42 | 0 | 100 |
| `src/Pencil2.Domain/Issuance/` | ready | 42 | 0 | 100 |
| `src/Pencil2.UI/Converters/` | ready | 45 | 0 | 98 |
| `src/Pencil2.App/Grades/Views/` | ready | 175 | 0 | 82 |
| `src/Pencil2.Domain/Importing/` | ready | 33 | 0 | 100 |
| `src/Pencil2.Domain/Staff/` | caution | 115 | 4 | 88 |
| `src/Pencil2.UI/Accessibility/` | caution | 98 | 1 | 89 |
| `src/Pencil2.App/Councils/Views/` | ready | 42 | 0 | 96 |
| `src/Pencil2.App/Exams/Views/` | ready | 27 | 0 | 100 |
| `src/Pencil2.App/Students/Views/` | ready | 162 | 0 | 83 |
| `src/Pencil2.App/Dashboard/Views/` | ready | 9 | 0 | 100 |
| `src/Pencil2.App/Orientation/Views/` | ready | 9 | 0 | 100 |
| `src/Pencil2.App/Teachers/Views/` | ready | 198 | 0 | 83 |
| `src/Pencil2.Application/Common/` | ready | 9 | 0 | 100 |
| `src/Pencil2.App/Exams/` | ready | 215 | 0 | 69 |
| `src/Pencil2.Domain/Common/` | ready | 57 | 0 | 84 |
| `src/Pencil2.App/Correspondence/Documents/` | caution | 315 | 1 | 71 |
| `src/Pencil2.Application/Data/` | ready | 6 | 0 | 95 |
| `src/Pencil2.App/Reports/` | ready | 154 | 0 | 73 |
| `src/Pencil2.App/Common/Errors/` | caution | 229 | 1 | 66 |
| `src/Pencil2.App/UnresolvedWorklist/` | ready | 189 | 0 | 71 |
| `src/Pencil2.App/Absences/Views/` | ready | 250 | 0 | 69 |
| `src/Pencil2.App/Orientation/Documents/` | ready | 516 | 0 | 62 |
| `src/Pencil2.Application/Issuance/` | caution | 343 | 2 | 71 |
| `src/Pencil2.Infrastructure/Data/Grades/` | caution | 295 | 1 | 58 |
| `src/Pencil2.UI/Gallery/` | ready | 320 | 0 | 66 |
| `tools/NavPerf/Results.cs` | ready | 99 | 0 | 95 |
| `src/Pencil2.Application/Calendar/` | ready | 209 | 0 | 62 |
| `src/Pencil2.App/Common/Session/` | ready | 141 | 0 | 63 |
| `src/Pencil2.App/StudentProfile/Views/` | ready | 282 | 0 | 58 |
| `src/Pencil2.Domain/Calendar/` | caution | 249 | 6 | 58 |
| `src/Pencil2.UI/Icons.cs` | ready | 43 | 0 | 99 |
| `src/Pencil2.App/Councils/Documents/` | caution | 588 | 0 | 49 |
| `src/Pencil2.UI/UiText.cs` | ready | 27 | 0 | 99 |
| `src/Pencil2.Infrastructure/AttadbirImport/` | ready | 67 | 0 | 87 |
| `tools/NavPerf/StallSampler.cs` | ready | 154 | 0 | 76 |
| `src/Pencil2.Infrastructure/Data/Issuance/` | ready | 114 | 0 | 74 |
| `src/Pencil2.UI/AssemblyInfo.cs` | ready | 10 | 0 | 100 |
| `src/Pencil2.UI/Theming/` | caution | 260 | 8 | 52 |
| `src/Pencil2.App/Reports/Views/` | ready | 9 | 0 | 98 |
| `src/Pencil2.App/StageRules/Views/` | ready | 9 | 0 | 98 |
| `src/Pencil2.Domain/Absences/` | caution | 323 | 13 | 46 |
| `src/Pencil2.Infrastructure/Data/Absences/` | caution | 12 | 1 | 97 |
| `src/Pencil2.App/Common/Mvvm/` | caution | 273 | 2 | 48 |
| `src/Pencil2.App/Correspondence/Views/` | ready | 18 | 0 | 93 |
| `src/Pencil2.App/Grades/Documents/` | caution | 817 | 1 | 43 |
| `src/Pencil2.App/StudentProfile/Tabs/` | caution | 770 | 0 | 45 |
| `src/Pencil2.Infrastructure/Data/Councils/` | ready | 214 | 0 | 67 |
| `src/Pencil2.Application/ImportCenter/Absences/` | caution | 816 | 0 | 44 |
| `src/Pencil2.App/Navigation/` | caution | 562 | 9 | 34 |
| `tools/NavPerf/Options.cs` | ready | 304 | 0 | 65 |
| `src/Pencil2.App/Teachers/Documents/` | caution | 1156 | 4 | 36 |
| `src/Pencil2.Infrastructure/Reporting/` | caution | 881 | 2 | 33 |
| `tools/NavPerf/Seeding.cs` | ready | 332 | 0 | 54 |
| `src/Pencil2.Domain/Students/` | caution | 596 | 13 | 27 |
| `tools/NavPerf/HarnessHost.cs` | caution | 216 | 0 | 62 |
| `src/Pencil2.App/Correspondence/` | caution | 795 | 1 | 37 |
| `tools/ImportBatchCrashProbe/Program.cs` | ready | 251 | 0 | 59 |
| `tools/PdfSpike/Program.cs` | ready | 376 | 1 | 56 |
| `src/Pencil2.App/Orientation/` | caution | 1043 | 0 | 36 |
| `src/Pencil2.App/Timetable/Views/` | caution | 888 | 0 | 35 |
| `src/Pencil2.Domain/Profile/` | caution | 675 | 10 | 38 |
| `src/Pencil2.UI/Behaviors/` | caution | 1310 | 50 | 33 |
| `src/Pencil2.App/App.xaml.cs` | ready | 350 | 0 | 54 |
| `src/Pencil2.Application/ImportCenter/Ppr/` | caution | 970 | 0 | 25 |
| `src/Pencil2.App/Councils/` | caution | 1092 | 0 | 24 |
| `src/Pencil2.App/Diagnostics/` | caution | 824 | 0 | 23 |
| `src/Pencil2.Application/Councils/` | caution | 1229 | 0 | 22 |
| `src/Pencil2.App/Settings/` | caution | 1198 | 0 | 15 |
| `src/Pencil2.App/Timetable/Output/` | caution | 1246 | 6 | 8 |
| `src/Pencil2.App/Absences/Documents/` | caution | 1469 | 3 | 3 |
| `src/Pencil2.App/Shell/` | caution | 1199 | 1 | 8 |
| `src/Pencil2.Infrastructure/Importer/LookupResolve/` | caution | 3179 | 15 | 0 |
| `src/Pencil2.App/Startup/` | caution | 1101 | 0 | 7 |
| `src/Pencil2.Infrastructure/Backup/` | caution | 1157 | 1 | 0 |
| `src/Pencil2.Infrastructure/Importer/` | caution | 2048 | 8 | 0 |
| `src/Pencil2.App/Absences/` | caution | 2602 | 2 | 0 |
| `src/Pencil2.App/Timetable/` | caution | 5371 | 15 | 0 |
| `src/Pencil2.Application/Absences/` | caution | 1348 | 6 | 0 |
| `src/Pencil2.Infrastructure/Data/Lookups/` | caution | 1266 | 4 | 0 |
| `src/Pencil2.App/ImportCenter/` | caution | 5694 | 10 | 0 |
| `src/Pencil2.App/StageRules/` | caution | 1989 | 6 | 0 |
| `src/Pencil2.Infrastructure/Data/StageRules/` | caution | 4621 | 2 | 0 |
| `src/Pencil2.Infrastructure/Encryption/` | caution | 1732 | 23 | 0 |
| `src/Pencil2.Infrastructure/Repositories/` | caution | 10626 | 0 | 0 |
| `src/Pencil2.UI/Controls/` | caution | 3334 | 10 | 0 |
| `tools/NavPerf/ReportWriter.cs` | caution | 1068 | 0 | 19 |
| `src/Pencil2.App/Common/Documents/` | caution | 2459 | 12 | 0 |
| `src/Pencil2.App/Dashboard/` | caution | 1646 | 0 | 0 |
| `src/Pencil2.App/Grades/` | caution | 3645 | 0 | 0 |
| `src/Pencil2.App/Staff/` | caution | 7361 | 0 | 0 |
| `src/Pencil2.App/StudentProfile/` | caution | 3324 | 4 | 0 |
| `src/Pencil2.App/Students/` | caution | 3866 | 2 | 0 |
| `src/Pencil2.Infrastructure/Audit/` | caution | 1204 | 3 | 0 |
| `src/Pencil2.Infrastructure/Data/` | caution | 9316 | 13 | 0 |
| `src/Pencil2.App/Services/` | caution | 2107 | 21 | 0 |
| `src/Pencil2.App/Teachers/` | caution | 5479 | 9 | 0 |
| `src/Pencil2.Infrastructure/Migrations/` | caution | 86707 | 0 | 0 |
| `tools/NavPerf/UiMeasurements.cs` | caution | 1253 | 0 | 0 |

Regenerate with `rust-anything map --write`. Commit this file: when the original changes upstream, the next map marks every port whose recording it outdated.
