using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Pencil2.App.Tests.Common;

public sealed class CommandErrorSinkTests
{
    private const string FixedId = "TESTID01";

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = new();

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private static (CommandErrorSink Sink, CollectingSink LogSink, List<(string Message, MessageSeverity Severity)> Toasts, ResxLocalizer Localizer)
        CreateHarness(string? fixedId = FixedId)
    {
        var localizer = new ResxLocalizer();
        var messages = new WpfMessageService(localizer);
        var toasts = new List<(string Message, MessageSeverity Severity)>();
        messages.ToastRaised += (_, t) => toasts.Add(t);

        var logSink = new CollectingSink();
        var logger = new LoggerConfiguration().WriteTo.Sink(logSink).CreateLogger();

        var sink = new CommandErrorSink(
            messages,
            localizer,
            fixedId is null ? null : () => fixedId,
            logger);

        return (sink, logSink, toasts, localizer);
    }

    [Fact]
    public void StudentValidationExceptionReportsWarningToastAndInformationLogWithoutExceptionOrId()
    {
        var (sink, logSink, toasts, _) = CreateHarness();

        var ex = new StudentValidationException("رمز التلميذ مطلوب");
        sink.Report(ex);

        var toast = Assert.Single(toasts);
        Assert.Equal("رمز التلميذ مطلوب", toast.Message);
        Assert.Equal(MessageSeverity.Warning, toast.Severity);

        var log = Assert.Single(logSink.Events);
        Assert.Equal(LogEventLevel.Information, log.Level);
        Assert.Null(log.Exception);
        Assert.False(log.Properties.ContainsKey("ErrorId"));
        Assert.True(log.Properties.TryGetValue("ExceptionType", out var typeVal));
        Assert.Equal(nameof(StudentValidationException), ((ScalarValue)typeVal).Value);
    }

    [Fact]
    public void AuthorizationExceptionReportsWarningToastAndCarriesErrorCodeInLog()
    {
        var (sink, logSink, toasts, localizer) = CreateHarness();

        var ex = new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        sink.Report(ex);

        var toast = Assert.Single(toasts);
        Assert.Equal(localizer.GetString("Errors.FORBIDDEN"), toast.Message);
        Assert.Equal(MessageSeverity.Warning, toast.Severity);

        var log = Assert.Single(logSink.Events);
        Assert.Equal(LogEventLevel.Information, log.Level);
        Assert.Null(log.Exception);
        Assert.True(log.Properties.TryGetValue("ErrorCode", out var codeVal));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, ((ScalarValue)codeVal).Value);
    }

    [Fact]
    public void ViewerWriteShowsTheLocalizedArabicForbiddenText()
    {
        var (sink, _, toasts, localizer) = CreateHarness();
        ActorContext viewer = new(9, "C", new HashSet<string> { "viewer" });

        AuthorizationException error = Assert.Throws<AuthorizationException>(
            () => AccessPolicy.Require(viewer, Capability.GradesWrite));
        sink.Report(error);

        var toast = Assert.Single(toasts);
        Assert.Equal(localizer.GetString("Errors.FORBIDDEN"), toast.Message);
        Assert.NotEqual("This operation requires a non-viewer role.", toast.Message);
        Assert.Equal(MessageSeverity.Warning, toast.Severity);
    }

    [Fact]
    public void ExpectedFailureWithoutAResxKeyKeepsItsMessage()
    {
        var (sink, _, toasts, _) = CreateHarness();

        sink.Report(new BusinessRuleException("قاعدة مخصصة", "NO_SUCH_CODE"));

        Assert.Equal("قاعدة مخصصة", Assert.Single(toasts).Message);
    }

    [Fact]
    public void InvalidOperationExceptionReportsErrorToastWithReferenceIdHidingRawMessage()
    {
        var (sink, logSink, toasts, localizer) = CreateHarness();

        var ex = new InvalidOperationException("internal detail");
        sink.Report(ex);

        var toast = Assert.Single(toasts);
        string expectedRefSuffix = " " + localizer.GetString(KnownFailureKeys.Reference, FixedId);
        string expectedToast = localizer.GetString("ErrorUnexpected") + expectedRefSuffix;

        Assert.Equal(expectedToast, toast.Message);
        Assert.Equal(MessageSeverity.Error, toast.Severity);
        Assert.DoesNotContain("internal detail", toast.Message);

        var log = Assert.Single(logSink.Events);
        Assert.Equal(LogEventLevel.Error, log.Level);
        Assert.Same(ex, log.Exception);
        Assert.True(log.Properties.TryGetValue("ErrorId", out var idVal));
        Assert.Equal(FixedId, ((ScalarValue)idVal).Value);
    }

    [Fact]
    public void DbUpdateExceptionWrappingSqliteUniqueReportsDuplicateToastWithReferenceSuffix()
    {
        var (sink, logSink, toasts, localizer) = CreateHarness();

        var sqliteUnique = new SqliteException("UNIQUE constraint failed: t.col", 19, 2067);
        var dbEx = new DbUpdateException("db update failed", sqliteUnique);
        sink.Report(dbEx);

        var toast = Assert.Single(toasts);
        string expectedRefSuffix = " " + localizer.GetString(KnownFailureKeys.Reference, FixedId);
        string expectedToast = localizer.GetString(KnownFailureKeys.DuplicateRecord) + expectedRefSuffix;

        Assert.Equal(expectedToast, toast.Message);
        Assert.Equal(MessageSeverity.Error, toast.Severity);

        var log = Assert.Single(logSink.Events);
        Assert.Equal(LogEventLevel.Error, log.Level);
        Assert.Same(dbEx, log.Exception);
        Assert.True(log.Properties.TryGetValue("ErrorId", out var idVal));
        Assert.Equal(FixedId, ((ScalarValue)idVal).Value);
        Assert.True(log.Properties.TryGetValue("MessageKey", out var keyVal));
        Assert.Equal(KnownFailureKeys.DuplicateRecord, ((ScalarValue)keyVal).Value);
    }

    [Fact]
    public void OperationCanceledExceptionProducesNoToastAndNoLog()
    {
        var (sink, logSink, toasts, _) = CreateHarness();

        sink.Report(new OperationCanceledException());

        Assert.Empty(toasts);
        Assert.Empty(logSink.Events);
    }

    [Fact]
    public void AggregateExceptionOfCancellationsProducesNoToastAndNoLog()
    {
        var (sink, logSink, toasts, _) = CreateHarness();

        var agg = new AggregateException(new OperationCanceledException(), new TaskCanceledException());
        sink.Report(agg);

        Assert.Empty(toasts);
        Assert.Empty(logSink.Events);
    }

    [Fact]
    public void DescribeReturnsMatchingUserErrorWithoutRaisingToast()
    {
        var (sink, logSink, toasts, localizer) = CreateHarness();

        var ex = new InvalidOperationException("boom");
        var described = sink.Describe(ex);

        Assert.Empty(toasts); // no toast raised
        Assert.Single(logSink.Events); // but logged

        string expectedSuffix = " " + localizer.GetString(KnownFailureKeys.Reference, FixedId);
        string expectedMessage = localizer.GetString("ErrorUnexpected") + expectedSuffix;

        Assert.Equal(ErrorKind.Unexpected, described.Kind);
        Assert.Equal(expectedMessage, described.Message);
        Assert.Equal(MessageSeverity.Error, described.Severity);
        Assert.Equal(FixedId, described.ErrorId);
        Assert.Equal(expectedSuffix, described.ReferenceSuffix);

        // When Report is called on the same type, toast matches Describe
        sink.Report(ex);
        var toast = Assert.Single(toasts);
        Assert.Equal(described.Message, toast.Message);
        Assert.Equal(described.Severity, toast.Severity);
    }

    [Fact]
    public void ExpectedExceptionWithBlankMessageFallsBackToErrorUnexpected()
    {
        var (sink, _, toasts, localizer) = CreateHarness();

        var blankExpected = new BusinessRuleException("   ");
        sink.Report(blankExpected);

        var toast = Assert.Single(toasts);
        Assert.Equal(localizer.GetString("ErrorUnexpected"), toast.Message);
        Assert.Equal(MessageSeverity.Warning, toast.Severity);
    }

    [Fact]
    public void NewErrorIdReturnsEightUppercaseHexDigits()
    {
        string id1 = CommandErrorSink.NewErrorId();
        string id2 = CommandErrorSink.NewErrorId();

        Assert.Equal(8, id1.Length);
        Assert.Equal(8, id2.Length);
        Assert.NotEqual(id1, id2);
        Assert.Matches("^[A-F0-9]{8}$", id1);
        Assert.Matches("^[A-F0-9]{8}$", id2);
    }

    [Fact]
    public void NullExceptionThrowsArgumentNullException()
    {
        var (sink, _, _, _) = CreateHarness();

        Assert.Throws<ArgumentNullException>(() => sink.Report(null!));
        Assert.Throws<ArgumentNullException>(() => sink.Describe(null!));
    }

    [Fact]
    public void ContextualArabicForbiddenAndYearClosedMessagesArePreservedInArabicCulture()
    {
        var (sink, _, toasts, localizer) = CreateHarness();
        localizer.CurrentCulture = new System.Globalization.CultureInfo("ar");

        sink.Report(new AuthorizationException(AuthorizationErrorCodes.Forbidden, "لا يمكن تعديل نقط هذا القسم المعتمد."));
        sink.Report(new BusinessRuleException("الفترة الأولى مغلقة للتعديل.", "YEAR_CLOSED"));
        sink.Report(new BusinessRuleException("التصحيح مخصص للسنوات السابقة فقط.", "NON_CURRENT_SCHOOL_YEAR"));
        sink.Report(new BusinessRuleException("لا يمكن الجمع بين النقطة والغياب المبرر.", "RULES_INPUT_INVALID"));

        Assert.Equal(4, toasts.Count);
        Assert.Equal("لا يمكن تعديل نقط هذا القسم المعتمد.", toasts[0].Message);
        Assert.Equal("الفترة الأولى مغلقة للتعديل.", toasts[1].Message);
        Assert.Equal("التصحيح مخصص للسنوات السابقة فقط.", toasts[2].Message);
        Assert.Equal("لا يمكن الجمع بين النقطة والغياب المبرر.", toasts[3].Message);
    }

    [Fact]
    public void ContextualArabicForbiddenUsesLocalizedFrenchKeyWhenCultureIsFrench()
    {
        var (sink, _, toasts, localizer) = CreateHarness();
        localizer.CurrentCulture = new System.Globalization.CultureInfo("fr");

        sink.Report(new AuthorizationException(AuthorizationErrorCodes.Forbidden, "لا يمكن تعديل نقط هذا القسم المعتمد."));
        sink.Report(new BusinessRuleException("الفترة الأولى مغلقة للتعديل.", "YEAR_CLOSED"));

        Assert.Equal(2, toasts.Count);
        Assert.Equal(localizer.GetString("Errors.FORBIDDEN"), toasts[0].Message);
        Assert.Equal(localizer.GetString("Errors.YEAR_CLOSED"), toasts[1].Message);
    }

    [Fact]
    public void AttendanceScheduleRejectionDisplaysServerBusinessMessage()
    {
        var (sink, _, toasts, _) = CreateHarness();
        const string message = "لا توجد حصص مجدولة للأستاذ(ة) في جدول الحصص. يرجى التحقق من مطابقة الأستاذ أو تصحيح الربط في جدول الحصص.";
        sink.Report(new Pencil2ApiException(
            HttpStatusCode.UnprocessableEntity, "BUSINESS_RULE_VIOLATION", message, "BusinessRule"));

        var toast = Assert.Single(toasts);
        Assert.Equal(message, toast.Message);
        Assert.Equal(MessageSeverity.Warning, toast.Severity);
    }

    [Fact]
    public void MismatchedPlaceholdersInLocalizedExpectedErrorFallBackToUnformattedTemplate()
    {
        var localizer = new StubFormatLocalizer("خطأ بصيغة {0} و {1}");
        var logger = new LoggerConfiguration().CreateLogger();
        var ex = new FormattedUserFacingException("MISMATCHED", ["قيمة واحدة"]);

        UserError error = ErrorPresenter.Present(ex, localizer, logger, () => FixedId);

        Assert.Equal(ErrorKind.Expected, error.Kind);
        Assert.Equal("خطأ بصيغة {0} و {1}", error.Message);
    }

    private sealed class FormattedUserFacingException(string code, IReadOnlyList<object?> arguments)
        : UserFacingException("fallback")
    {
        public override string? Code => code;

        public override IReadOnlyList<object?> Arguments => arguments;
    }

    private sealed class StubFormatLocalizer(string template) : ILocalizer
    {
        public System.Globalization.CultureInfo CurrentCulture { get; set; } = new("ar");

        public string GetString(string key) => template;

        public string GetString(string key, params object?[] args) =>
            string.Format(CurrentCulture, template, args);

        public bool TryGetString(string key, out string value)
        {
            value = template;
            return true;
        }
    }
}
