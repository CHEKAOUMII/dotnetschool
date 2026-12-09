// Module entity sets + explicit configuration registration (see OnModelCreating).

using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using GradeImportBatch = Pencil2.Domain.Grading.GradeImportBatch;
using GradeImportChange = Pencil2.Domain.Grading.GradeImportChange;
using GradeRecord = Pencil2.Domain.Grading.GradeRecord;

namespace Pencil2.Infrastructure.Data;

public sealed partial class Pencil2DbContext
{
    public DbSet<StudentProfileData> StudentProfileData => Set<StudentProfileData>();
    public DbSet<StudentRiskSnapshot> StudentRiskSnapshots => Set<StudentRiskSnapshot>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<StudentFile> StudentFiles => Set<StudentFile>();
    public DbSet<StudentMovement> StudentMovements => Set<StudentMovement>();
    public DbSet<StudentTransfer> StudentTransfers => Set<StudentTransfer>();
    public DbSet<SchoolFileLetter> SchoolFileLetters => Set<SchoolFileLetter>();
    public DbSet<Absence> Absences => Set<Absence>();
    public DbSet<AbsenceDay> AbsenceDays => Set<AbsenceDay>();
    public DbSet<ClassSessionStatus> ClassSessionStatuses => Set<ClassSessionStatus>();
    public DbSet<CorrespondenceLetter> CorrespondenceLetters => Set<CorrespondenceLetter>();
    public DbSet<SchoolHolidayRow> SchoolHolidays => Set<SchoolHolidayRow>();

    public DbSet<UserAccount> Users => Set<UserAccount>();
    public DbSet<UserCycleAccessRow> UserCycleAccess => Set<UserCycleAccessRow>();
    public DbSet<SettingRow> Settings => Set<SettingRow>();
    public DbSet<SchoolIdentityRow> SchoolIdentity => Set<SchoolIdentityRow>();
    public DbSet<PageRoleAccessRow> PageRoleAccess => Set<PageRoleAccessRow>();
    public DbSet<LoginAttemptRow> LoginAttempts => Set<LoginAttemptRow>();
    public DbSet<SchoolYearRow> SchoolYears => Set<SchoolYearRow>();

    #region LOOKUPS-2A (step 2a owns this region)
    public DbSet<Cycle> Cycles => Set<Cycle>();
    public DbSet<EducationLevel> EducationLevels => Set<EducationLevel>();
    public DbSet<EducationSubject> EducationSubjects => Set<EducationSubject>();
    public DbSet<Section> Sections => Set<Section>();
    public DbSet<StreamMaster> StreamMasters => Set<StreamMaster>();
    public DbSet<LevelAlias> LevelAliases => Set<LevelAlias>();
    public DbSet<SubjectAlias> SubjectAliases => Set<SubjectAlias>();
    public DbSet<TeacherAlias> TeacherAliases => Set<TeacherAlias>();
    public DbSet<SectionAlias> SectionAliases => Set<SectionAlias>();
    public DbSet<CycleProfile> CycleProfiles => Set<CycleProfile>();
    public DbSet<CycleProfileAssignment> CycleProfileAssignments => Set<CycleProfileAssignment>();
    public DbSet<RuleSet> RuleSets => Set<RuleSet>();
    public DbSet<CoefficientRule> CoefficientRules => Set<CoefficientRule>();
    public DbSet<ExamCountRule> ExamCountRules => Set<ExamCountRule>();
    public DbSet<SubjectWeightRule> SubjectWeightRules => Set<SubjectWeightRule>();
    public DbSet<RuleChangeLog> RuleChangeLogs => Set<RuleChangeLog>();
    #region UNRESOLVED-2B (step 2b owns this region: UnresolvedReference only)
    public DbSet<UnresolvedReference> UnresolvedReferences => Set<UnresolvedReference>();
    #endregion
    #endregion

    #region MODEL3 (step 3 owns this region)
    public DbSet<Teacher> Teachers => Set<Teacher>();
    public DbSet<TeacherProfileDetails> TeacherProfileDetails => Set<TeacherProfileDetails>();
    public DbSet<TeacherQualification> TeacherQualifications => Set<TeacherQualification>();
    public DbSet<TeacherPostingRecord> TeacherPostingRecords => Set<TeacherPostingRecord>();
    public DbSet<TeacherCycleAffiliation> TeacherCycleAffiliations => Set<TeacherCycleAffiliation>();
    public DbSet<GradeRecord> Grades => Set<GradeRecord>();
    public DbSet<GradeImportBatch> GradeImportBatches => Set<GradeImportBatch>();
    public DbSet<GradeImportChange> GradeImportChanges => Set<GradeImportChange>();
    #endregion

    #region STAFF-REBUILD (staff-section rebuild plan §4.1: inspectors, staff operations,
    // timetable copy, performance inputs)
    public DbSet<Inspector> Inspectors => Set<Inspector>();
    public DbSet<StaffAttendanceRecord> StaffAttendanceRecords => Set<StaffAttendanceRecord>();
    public DbSet<WorkCertificate> WorkCertificates => Set<WorkCertificate>();
    public DbSet<CompensationSession> CompensationSessions => Set<CompensationSession>();
    public DbSet<SystemTag> SystemTags => Set<SystemTag>();
    public DbSet<TimetableDataRow> TimetableData => Set<TimetableDataRow>();
    public DbSet<SupportSession> SupportSessions => Set<SupportSession>();
    #endregion

    #region FET-MAPPINGS (ticket 02: confirmed annual FET section mappings)
    public DbSet<FetSectionMapping> FetSectionMappings => Set<FetSectionMapping>();
    #endregion

    #region IMPORT-BOUNDARY (general import-attempt metadata)
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    #endregion

    #region CALCULATION-ISSUANCE (ticket 17: durable immutable calculation evidence)
    public DbSet<Pencil2.Domain.Issuance.CalculationIssuanceRecord> CalculationIssuances => Set<Pencil2.Domain.Issuance.CalculationIssuanceRecord>();
    public DbSet<Pencil2.Domain.Grades.ExamPaperReceipt> ExamPaperReceipts => Set<Pencil2.Domain.Grades.ExamPaperReceipt>();
    public DbSet<Pencil2.Domain.Grades.ExamPaperReceiptEvent> ExamPaperReceiptEvents => Set<Pencil2.Domain.Grades.ExamPaperReceiptEvent>();
    public DbSet<Pencil2.Domain.Councils.ClassCouncilDecision> ClassCouncilDecisions => Set<Pencil2.Domain.Councils.ClassCouncilDecision>();
    public DbSet<StudentOrientation> StudentOrientations => Set<StudentOrientation>();
    #endregion

    static partial void ConfigureModuleEntities(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new WorkCertificateConfiguration());
        modelBuilder.ApplyConfiguration(new StudentProfileDataConfiguration());
        modelBuilder.ApplyConfiguration(new StudentRiskSnapshotConfiguration());
        modelBuilder.ApplyConfiguration(new StudentEntityConfiguration());
        modelBuilder.ApplyConfiguration(new StudentFileEntityConfiguration());
        modelBuilder.ApplyConfiguration(new StudentMovementEntityConfiguration());
        modelBuilder.ApplyConfiguration(new StudentTransferConfiguration());
        modelBuilder.ApplyConfiguration(new SchoolFileLetterConfiguration());
        modelBuilder.ApplyConfiguration(new AbsenceEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AbsenceDayEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ClassSessionStatusEntityConfiguration());
        modelBuilder.ApplyConfiguration(new CorrespondenceLetterEntityConfiguration());
        modelBuilder.ApplyConfiguration(new UserAccountConfiguration());
        modelBuilder.ApplyConfiguration(new UserCycleAccessConfiguration());
        modelBuilder.ApplyConfiguration(new SettingRowConfiguration());
        modelBuilder.ApplyConfiguration(new SchoolIdentityRowConfiguration());
        modelBuilder.ApplyConfiguration(new PageRoleAccessConfiguration());
        modelBuilder.ApplyConfiguration(new LoginAttemptConfiguration());
        modelBuilder.ApplyConfiguration(new SchoolYearEntityConfiguration());
        modelBuilder.ApplyConfiguration(new SchoolHolidayConfiguration());

        #region LOOKUPS-2A (step 2a owns this region)
        modelBuilder.ApplyConfiguration(new Lookups.CycleEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.EducationLevelEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.EducationSubjectEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.SectionEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.StreamMasterEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.LevelAliasEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.SubjectAliasEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.TeacherAliasEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.SectionAliasEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.CycleProfileEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.CycleProfileAssignmentEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.RuleSetEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.CoefficientRuleEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.ExamCountRuleEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.SubjectWeightRuleEntityConfiguration());
        modelBuilder.ApplyConfiguration(new Lookups.RuleChangeLogEntityConfiguration());
        #region UNRESOLVED-2B (step 2b owns this region: UnresolvedReference only)
        modelBuilder.ApplyConfiguration(new UnresolvedReferenceEntityConfiguration());
        #endregion
        #endregion
        #region MODEL3 (step 3 owns this region)
        modelBuilder.ApplyConfiguration(new TeacherEntityConfiguration());
        modelBuilder.ApplyConfiguration(new TeacherProfileDetailsEntityConfiguration());
        modelBuilder.ApplyConfiguration(new TeacherQualificationEntityConfiguration());
        modelBuilder.ApplyConfiguration(new TeacherPostingRecordEntityConfiguration());
        modelBuilder.ApplyConfiguration(new StudentLookupIndexConfiguration());
        modelBuilder.ApplyConfiguration(new AbsenceLookupIndexConfiguration());
        modelBuilder.ApplyConfiguration(new CorrespondenceLookupIndexConfiguration());
        modelBuilder.ApplyConfiguration(new StudentLookupForeignKeyConfiguration());
        modelBuilder.ApplyConfiguration(new GradeLookupConfiguration());
        modelBuilder.ApplyConfiguration(new GradeImportBatchConfiguration());
        modelBuilder.ApplyConfiguration(new GradeImportChangeConfiguration());
        modelBuilder.ApplyConfiguration(new TeacherAssignmentLookupConfiguration());
        modelBuilder.ApplyConfiguration(new TeacherAffiliationLookupConfiguration());
        modelBuilder.ApplyConfiguration(new TeacherAliasLookupConfiguration());
        modelBuilder.ApplyConfiguration(new CoefficientRuleLookupConfiguration());
        modelBuilder.ApplyConfiguration(new ExamCountRuleLookupConfiguration());
        modelBuilder.ApplyConfiguration(new SubjectWeightRuleLookupConfiguration());
        modelBuilder.ApplyConfiguration(new SectionLookupConfiguration());
        modelBuilder.ApplyConfiguration(new LevelAliasLookupConfiguration());
        modelBuilder.ApplyConfiguration(new SubjectAliasLookupConfiguration());
        modelBuilder.ApplyConfiguration(new UserCycleAccessLookupConfiguration());
        modelBuilder.ApplyConfiguration(new CycleProfileAssignmentLookupConfiguration());
        #endregion
        #region STAFF-REBUILD (staff-section rebuild plan §4.1)
        modelBuilder.ApplyConfiguration(new InspectorEntityConfiguration());
        modelBuilder.ApplyConfiguration(new StaffAttendanceRecordEntityConfiguration());
        modelBuilder.ApplyConfiguration(new CompensationSessionEntityConfiguration());
        modelBuilder.ApplyConfiguration(new SystemTagEntityConfiguration());
        modelBuilder.ApplyConfiguration(new TimetableDataRowEntityConfiguration());
        modelBuilder.ApplyConfiguration(new SupportSessionEntityConfiguration());
        modelBuilder.ApplyConfiguration(new GradeTeacherIdentityConfiguration());
        #endregion
        #region FET-MAPPINGS (ticket 02: confirmed annual FET section mappings)
        modelBuilder.ApplyConfiguration(new Lookups.FetSectionMappingEntityConfiguration());
        #endregion
        #region IMPORT-BOUNDARY (general import-attempt metadata)
        modelBuilder.ApplyConfiguration(new ImportBatchEntityConfiguration());
        #endregion
        #region CALCULATION-ISSUANCE (ticket 17: durable immutable calculation evidence)
        modelBuilder.ApplyConfiguration(new Issuance.CalculationIssuanceConfiguration());
        modelBuilder.ApplyConfiguration(new Data.Grades.ExamPaperReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new Data.Grades.ExamPaperReceiptEventConfiguration());
        modelBuilder.ApplyConfiguration(new Data.Councils.ClassCouncilDecisionConfiguration());
        modelBuilder.ApplyConfiguration(new StudentOrientationEntityConfiguration());
        #endregion
        modelBuilder.ApplyUtcTextConventions();
    }
}
