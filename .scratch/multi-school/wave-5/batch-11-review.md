# مراجعة الدفعة 11 المستقلة — 14 ديسمبر 2026

نجح التحقق المحلي على PostgreSQL 19 ببيانات اصطناعية. اعتماد التشغيل معلّق. لم نستخدم بيانات مدرسة حقيقية أو ننشر شيئاً.

## الاختبارات

- شغّلنا Pencil2.Server.Tests بمرشح FullyQualifiedName~MultiSchool.Batch11 و xUnit.MaxParallelThreads=1. نجحت 44 من 44 بلا تخطٍّ في تشغيل واحد بعد إيقاف التمارين الموازية. لم نعد تشغيل كامل اختبارات المشروع.
- نجحت 13 من 13 عبر python -B -m unittest discover -s deploy/postgresql/monitoring/tests -p test_batch11_integrity.py.
- لم نعتمد نتيجة التسليم 43/44 أو نجمع المحاولات المنفصلة. في أول تشغيل مستقل بالتزامن مع تمارين أخرى نجحت 42/44 وتجاوز المئين 95 للمدرسة أ حدّين، 3352 مقابل 3000 مللي ثانية أثناء التفريغ و5175 مقابل 5000 عند ثمانية عمّال. أبقينا الحدود دون تغيير. تحسنت النتيجة في التشغيل المنفصل ولا يثبت ذلك تحمل الحمل المركب.

| الحمل | المئين 95 أ بالمللي ثانية | المئين 95 ب | النجاح |
|---|---:|---:|---:|
| خمسة عمّال لكل مدرسة | 2873.6 | 2863.9 | 100% |
| ثمانية لكل مدرسة | 4544.7 | 4545.4 | 100% |
| 67 عملية تفريغ للمدرسة ب | 2456.8 | 2462.5 | 100% |

بلغت ذروة الاتصالات في تجربة الثمانية 9 و8، ولم يُفرض سقف اتصالات على الدورين. عند سحب CONNECT من ب رُفضت محاولاتها الخمس ونجحت 60 كتابة في أ خلال النافذة.

## الاسترجاع والبناء

أصلحنا في pitr-restore.ps1 أخطاء الصياغة والمسارات وخيار بيان pg_basebackup ووقت الهدف ليقع بعد تثبيت المعاملة الأولى، وأرشفنا سجل الكتابة بعد تجاوز الهدف. عالجنا انتظار pg_ctl في سكربتي الاسترجاع والبناء على Windows. تحقّق rebuild-empty-cluster.ps1 من مسار العنقود ومنفذه عند إعادة الاستخدام، وحوّل نوع defaclobjtype صراحة إلى نص عند مقارنة المنح.

- O05 نفّذنا استرجاعاً فعلياً من نسخة أساسية وسجلات WAL في عنقود منفصل لكل تمرين. ظهرت علامة ما قبل الهدف وغابت التالية، ونجحت الكتابة والتحقق من المدرسة أ. أعاد فحص الأرشيف صفرًا وتوقفت النسختان المسترجعتان. تطابقت بصمتا SHA256 مع ملفي التفريغ المستخرجين.
- في كل من المدرسة ب والسجل مرّت ثانيتان من الهدف إلى العطل المصطنع و21 ثانية من اكتشافه إلى التحقق. هذه مدد لبيانات اختبار صغيرة. لا تقيس عدد السجلات المفقودة أو مدة إعادة الخدمة الكاملة.
- O08 نجح 23 فحصاً في كل من بناء جديد وإعادتين مع تطابق الهويات وبقاء التوجيه مغلقاً. يغطي ذلك الهيكل والأدوار والمنح ولا يثبت استرجاع جميع ملفات المدارس ومفاتيحها.
- O04 تحقق التفريغ ولم تتوفر أداة age ولا مستلم تجريبي. يبقى إثبات تشفير النسخة وفكها واسترجاعها، ثم إعادة التمرين بحجم ممثل للخدمة مع الملفات والجلسات. حدود D03 المقترحة 15 دقيقة لنقطة الاستعادة وساعتان للمدرسة ونصف ساعة للسجل تتطلب اعتماداً تشغيلياً موثقاً قبل إغلاق الدفعة.

## بصمات الأدلة المؤقتة قبل التنظيف

~~~text
cleanrun.trx A736AE3841D300849AC0E106CEAD4807C6B5700A49FB5AA21065CA26CF9F9A1B
Registry 7cfa70dda18db2499c1dfea81ca1a02ee8364ef4bda5802f49d40b8d69b8bef6
SchoolB af0b83c0492d6747fdf9d4d236a31fb887ea064ec3b1053ac2dad17da33fc451
~~~

## حالات التشغيل النهائي
- Passed O10IntegrityMonitoringTests.MissingIntermediateSegmentInManifestIsRejected (00:00:00.2938592)
- Passed O10IntegrityMonitoringTests.CleanRecheckAfterRepairClearsTheBlock (00:00:00.5625620)
- Passed O04EncryptedBackupTests.BackupScriptDiscoversRegistryAndEveryTenantStatusPerTarget (00:00:00.0070558)
- Passed O07CredentialRotationTests.O07DestinationMoveServesOnlyNewDatabase (00:00:17.2177531)
- Passed O07CredentialRotationTests.O07ConcurrentRotationRaceHasSingleWinner (00:00:11.1633473)
- Passed O05PointInTimeRecoveryTests.SessionWithoutAccessGenerationIsNeverValidAfterRestore (00:00:00.0000995)
- Passed O08EmptyClusterRebuildTests.SchoolIdentityMatchesRegistryRowAndAMismatchedDestinationIsDetected (00:00:06.5225588)
- Passed O10IntegrityMonitoringTests.MissingMeasurementEvidenceIsRejected (00:00:00.2783433)
- Passed O10IntegrityMonitoringTests.CorruptSegmentIsRejected (00:00:00.2928188)
- Passed O05PointInTimeRecoveryTests.SessionAccessGenerationMustMatchLiveRegistryGeneration (00:00:00.0003377)
- Passed O05PointInTimeRecoveryTests.MeasurementWithinProposedTargetsIsSimulationOnlyNotOperationalAcceptance (00:00:00.0036171)
- Passed O10IntegrityMonitoringTests.StaleRecoverablePointBeyondProposedRpoIsRejected (00:00:00.2919561)
- Passed O04EncryptedBackupTests.BackupScriptKeepsAgeStreamingMoroccoOnlyAndRetentionPolicy (00:00:00.0041575)
- Passed O08EmptyClusterRebuildTests.EveryLimitedRoleConnectsToItsOwnDatabaseAndIsDenied42501InEveryOther (00:00:00.9088973)
- Passed O06ConnectionBudgetTests.O06SharedSourceBetweenContextsPoolWaitReleaseAndCredentialRotation (00:00:12.9221295)
- Passed O05PointInTimeRecoveryTests.SchoolBPointInTimeMarkersAfterTargetAreDiscardedWhileSchoolAContinuesUnaffected (00:00:00.9757874)
- Passed O07CredentialRotationTests.O07AccessGenerationRaiseRevokesOnlyThatSchoolsSessions (00:00:12.4740548)
- Passed O10IntegrityMonitoringTests.ArchiveStatusGapIsRejected (00:00:00.2883144)
- Passed O04EncryptedBackupTests.O04DiscoveryIncludesRegistryActiveSuspendedAndMaintenanceSchools (00:00:15.7801396)
- Passed O07CredentialRotationTests.O07CredentialRotationRejectsOldPasswordAndSession (00:00:13.8745195)
- Passed O05PointInTimeRecoveryTests.MeasurementWithinProposedTargetsIsSimulationOnlyNotOperationalAcceptance (00:00:00.0002359)
- Passed O05PointInTimeRecoveryTests.PitrScriptsDeclareWalArchiveBaseBackupPointInTimeRecoveryAndProposedTargets (00:00:00.0015952)
- Passed O08EmptyClusterRebuildTests.SchoolAuditLogLosesUpdateAndDeleteWhenTheO08CarveOutIsApplied (00:00:00.5195925)
- Passed O04EncryptedBackupTests.O04OneFailingTargetIsIsolatedAndHealthyTargetsStayRecoverable (00:00:12.5005323)
- Passed O06ConnectionBudgetTests.O06Budget5ConcurrentLoginAndLoadRespectsLabBudget (00:01:35.7904649)
- Passed O06ConnectionBudgetTests.O06Budget8ConcurrentLoginAndLoadRespectsLabBudget (00:01:56.4468139)
- Passed O05PointInTimeRecoveryTests.RegistryPointInTimeRestoreReproducesTenantDestinationSuspensionAndGenerationSeparatelyFromSchoolB (00:00:06.6816220)
- Passed O08EmptyClusterRebuildTests.PublicHasNoConnectOrTablePrivilegesOnRegistryOrSchoolDatabases (00:00:00.5704576)
- Passed O10IntegrityMonitoringTests.IntactChainSucceedsAndStampsSuccess (00:00:00.2926718)
- Passed O05PointInTimeRecoveryTests.SessionAccessGenerationMustMatchLiveRegistryGeneration (00:00:00.0023666)
- Passed O06ConnectionBudgetTests.O06SchoolBConnectRevokedSchoolAContinuesAndBRecovers (00:00:47.1661168)
- Passed O10IntegrityMonitoringTests.DeletedSegmentFileIsRejected (00:00:00.3162960)
- Passed O10IntegrityMonitoringTests.MissingPermanentFileIsRejectedWithNamedAlarm (00:00:00.2801697)
- Passed O10IntegrityMonitoringTests.CompanionScriptsShareTheReasonCodesAndSuccessBlock (00:00:00.0015995)
- Passed O08EmptyClusterRebuildTests.SchoolRuntimeHasSelectOnlyOnTenantIdentityAndMigrationHistory (00:00:00.9736817)
- Passed O04EncryptedBackupTests.CheckBackupScriptValidatesSidecarAndChecksEachDatabaseIndependently (00:00:00.0027797)
- Passed O04EncryptedBackupTests.O04FilesManifestRejectsMissingChangedAndSidecarMismatchFiles (00:00:00.1329905)
- Passed O05PointInTimeRecoveryTests.MeasurementMissingOrExceedingProposedTargetIsRejected (00:00:00.0007656)
- Passed O06ConnectionBudgetTests.O06PgDumpOfSchoolBWhileBothSchoolsWorkHealthySchoolUnaffected (00:00:59.9520646)
- Passed O10IntegrityMonitoringTests.OneByteChangeInPermanentFileIsRejected (00:00:00.2870150)
- Passed O08EmptyClusterRebuildTests.RoutingStaysClosedUntilInspectionCompletesAndOnlyVerifiedActiveTenantResolves (00:00:00.5904559)
- Passed O05PointInTimeRecoveryTests.PermanentFileManifestMissingFileAndFingerprintMismatchAreRejectedIntactPasses (00:00:00.0114757)
- Passed O08EmptyClusterRebuildTests.RegistryAuditLogIsAppendOnlyForAppenderSupportRouterAndAdministrator (00:00:00.9524346)
- Passed O05PointInTimeRecoveryTests.SessionAccessGenerationMustMatchLiveRegistryGeneration (00:00:00.0000056)
