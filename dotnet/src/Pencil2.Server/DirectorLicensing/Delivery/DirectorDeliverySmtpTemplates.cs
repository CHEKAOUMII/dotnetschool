// Arabic e-mail templates for director contact codes (stage 03) and
// threshold notifications (stages 09/15). Plain text only, UTF-8 encoded
// by the mailer: no HTML means no markup injection surface, and every
// interpolated value is either a server-issued code, a fixed threshold
// phrase, or an invariantly formatted deadline -- never user input.
// Unknown purposes/kinds fail closed (the template simply does not
// exist) instead of inventing a generic message an operator never
// approved; callers map that to their fail-closed unavailable error.
using System.Globalization;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>One rendered e-mail: Arabic subject and plain-text body.</summary>
internal sealed record DirectorDeliverySmtpEmail(string Subject, string Body);

/// <summary>Pure Arabic template rendering for SMTP delivery. No I/O, no logging.</summary>
internal static class DirectorDeliverySmtpTemplates
{
    /// <summary>
    /// Renders the one-time-code e-mail for a known identity purpose
    /// (Verify / Recovery / StepUp). Returns false for unknown purposes
    /// and for a code carrying CR/LF (header/body injection guard).
    /// </summary>
    internal static bool TryCreateForCode(string? purpose, string? code, out DirectorDeliverySmtpEmail email)
    {
        email = null!;
        if (string.IsNullOrWhiteSpace(code)
            || DirectorDeliverySmtpOptions.ContainsCrLf(code)
            || DirectorDeliverySmtpOptions.ContainsCrLf(purpose))
        {
            return false;
        }

        string trimmedCode = code.Trim();
        (string subject, string intro, string expiryNote) = purpose switch
        {
            DirectorIdentityPurposes.Verify => (
                "رمز التحقق من حساب المدير",
                "استخدم رمز التحقق التالي لتأكيد حساب المدير الخاص بك:",
                "ينتهي هذا الرمز خلال وقت قصير. لا تشاركه مع أي شخص."),
            DirectorIdentityPurposes.Recovery => (
                "رمز استعادة الوصول إلى حساب المدير",
                "استخدم رمز الاستعادة التالي لاستعادة الوصول إلى حساب المدير الخاص بك:",
                "ينتهي هذا الرمز خلال وقت قصير. لا تشاركه مع أي شخص."),
            DirectorIdentityPurposes.StepUp => (
                "رمز تأكيد الجهاز الجديد",
                "استخدم رمز التأكيد التالي لتأكيد تسجيل هذا الجهاز:",
                "ينتهي هذا الرمز خلال وقت قصير. لا تشاركه مع أي شخص."),
            _ => default((string, string, string)),
        };
        if (string.IsNullOrEmpty(subject))
        {
            return false;
        }

        email = new DirectorDeliverySmtpEmail(
            subject,
            string.Create(
                CultureInfo.InvariantCulture,
                $"مرحباً،\n\n{intro}\n\n{trimmedCode}\n\n{expiryNote}\n\nإذا لم تطلب هذا الرمز، فتجاهل هذه الرسالة."));
        return true;
    }

    /// <summary>
    /// Renders the threshold-reminder e-mail for a planned notification.
    /// The kind must agree with the source kind and threshold (the planner
    /// contract); anything else returns false and is never sent.
    /// </summary>
    internal static bool TryCreateForNotification(
        DirectorNotificationMessage message, out DirectorDeliverySmtpEmail email)
    {
        ArgumentNullException.ThrowIfNull(message);
        email = null!;

        if (string.IsNullOrWhiteSpace(message.Kind)
            || DirectorDeliverySmtpOptions.ContainsCrLf(message.Kind))
        {
            return false;
        }

        if (string.IsNullOrEmpty(message.SourceKind))
        {
            return TryCreateForNonThresholdNotification(message.Kind, out email);
        }

        if (!DirectorNotificationSourceKinds.IsKnown(message.SourceKind))
        {
            return false;
        }

        // Kind/source/threshold agreement: a mismatch means the message
        // was not produced by the planner contract, so do not improvise.
        string expectedKind;
        try
        {
            expectedKind = DirectorNotificationKinds.ForThreshold(message.SourceKind, message.ThresholdDays);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        if (!string.Equals(expectedKind, message.Kind, StringComparison.Ordinal))
        {
            return false;
        }

        bool isLicense = string.Equals(
            message.SourceKind, DirectorNotificationSourceKinds.License, StringComparison.Ordinal);
        bool isLastDay = message.ThresholdDays == 1;
        string subject = (isLicense, isLastDay) switch
        {
            (true, true) => "آخر يوم قبل انتهاء ترخيصك الشخصي في نِبراس",
            (true, false) => "اقترب موعد انتهاء ترخيصك الشخصي في نِبراس",
            (false, true) => "تنبيه: آخر يوم قبل حذف أرشيف المؤسسة",
            (false, false) => "تذكير: اقتراب موعد حذف أرشيف المؤسسة",
        };

        string remaining = isLastDay
            ? "تبقّى يوم واحد فقط"
            : $"تبقّى {DaysPhrase(message.ThresholdDays)} فقط";
        string lead = isLicense
            ? $"{remaining} على انتهاء ترخيصك الشخصي."
            : $"{remaining} على موعد حذف أرشيف المؤسسة.";
        string deadlineLine = message.DeadlineUtc is { } deadline
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"\n\nالموعد النهائي {DirectorCalendar.LocalTime(deadline):yyyy-MM-dd HH:mm} بتوقيت الدار البيضاء")
            : string.Empty;

        email = new DirectorDeliverySmtpEmail(
            subject,
            $"مرحباً،\n\n{lead}{deadlineLine}\n\nيرجى مراجعة حساب المدير الخاص بك لاتخاذ الإجراء اللازم قبل حلول الموعد النهائي.");
        return true;
    }

    private static bool TryCreateForNonThresholdNotification(string kind, out DirectorDeliverySmtpEmail email)
    {
        email = null!;
        (string subject, string body) = kind switch
        {
            DirectorNotificationKinds.SubscriptionRequestApproved => (
                "تم قبول طلب الاشتراك الشخصي في نِبراس",
                "مرحباً،\n\nتم قبول طلب الاشتراك الشخصي الخاص بك وتفعيل رصيدك.\n\nيرجى فتح حساب المدير الخاص بك للاطلاع على تفاصيل الترخيص وتاريخي السريان."),
            DirectorNotificationKinds.SubscriptionRequestRejected => (
                "قرار بشأن طلب الاشتراك الشخصي في نِبراس",
                "مرحباً،\n\nتعذر قبول طلب الاشتراك الشخصي المرسل.\n\nيرجى مراجعة حساب المدير الخاص بك للاطلاع على السبب المعلن وتقديم طلب جديد عند الاستعداد."),
            DirectorNotificationKinds.SubscriptionRequestNeedsInfo => (
                "مطلوب استكمال معلومات طلب الاشتراك في نِبراس",
                "مرحباً،\n\nيتطلب طلب الاشتراك الشخصي استكمال معلومات إضافية قبل البت فيه.\n\nيرجى فتح حساب المدير الخاص بك لمراجعة الملاحظة المعلنة وإعادة إرسال الطلب."),
            DirectorNotificationKinds.SubscriptionRequestResubmitted => (
                "تم استكمال طلب اشتراك وينتظر المراجعة",
                "مرحباً،\n\nقام مدير باستكمال معلومات طلب اشتراك في نِبراس.\n\nيرجى مراجعة لوحة مالك المنصة للبت في الإصدار الجديد من الطلب."),
            DirectorNotificationKinds.TransferConfirmed => (
                "تم تأكيد طلب الانتقال وتحديد موعد القطع",
                "مرحباً،\n\nتم تأكيد طلب الانتقال وتحديد موعد القطع من مالك المنصة.\n\nيرجى مراجعة حساب المدير الخاص بك للاطلاع على الموعد المعتمد."),
            DirectorNotificationKinds.TransferRejected => (
                "قرار بشأن طلب الانتقال في نِبراس",
                "مرحباً،\n\nتعذر قبول طلب الانتقال المقدم.\n\nيرجى مراجعة حساب المدير الخاص بك للاطلاع على السبب المعلن."),
            DirectorNotificationKinds.TransferCompleted => (
                "تم إكمال انتقال التكليف في نِبراس",
                "مرحباً،\n\nاكتمل تنفيذ انتقال التكليف الشخصي الخاص بك.\n\nيرجى فتح حساب المدير الخاص بك للمتابعة."),
            DirectorNotificationKinds.SecurityChanged => (
                "تنبيه أمني: تم تحديث بيانات استرداد حسابك الشخصي",
                "مرحباً،\n\nتم إكمال استعادة حساب المدير الشخصي الخاص بك وإبطال الجلسات السابقة.\n\nإذا لم تقم بهذا الإجراء، يرجى التواصل مع مالك المنصة فوراً."),
            DirectorNotificationKinds.ManualRecoveryRequested => (
                "تم تسجيل طلب استرجاع يدوي لحسابك الشخصي",
                "مرحباً،\n\nتم تسجيل طلب استرجاع يدوي لحساب المدير الخاص بك وهو قيد المراجعة من مالك المنصة.\n\nإذا لم تطلب ذلك، يرجى مراجعة أمان حسابك فوراً."),
            DirectorNotificationKinds.ArchiveHoldOverdue => (
                "تنبيه فوري: فوات موعد مراجعة أرشيف قيد التعليق",
                "مرحباً،\n\nتجاوز أحد الأرشيفات الموضوعة قيد التعليق موعد المراجعة المحدد دون حسم.\n\nيبقى الأرشيف مغلقاً ولن يُحرر تلقائياً. يرجى مراجعة لوحة مالك المنصة لاتخاذ القرار."),
            DirectorNotificationKinds.ArchiveHoldEscalation => (
                "تصعيد يومي: أرشيف قيد التعليق تجاوز موعد المراجعة",
                "مرحباً،\n\nما زال أحد الأرشيفات الموضوعة قيد التعليق متجاوزاً لموعد المراجعة المحدد دون حسم.\n\nيبقى الأرشيف مغلقاً ولن يُحرر تلقائياً. يرجى مراجعة لوحة مالك المنصة لحسم المانع."),
            _ => default((string, string)),
        };
        if (string.IsNullOrEmpty(subject))
        {
            return false;
        }

        email = new DirectorDeliverySmtpEmail(subject, body);
        return true;
    }

    /// <summary>Arabic day-count phrase: 1 يوم واحد, 2 يومان, 3-10 أيام, 11+ يوماً.</summary>
    internal static string DaysPhrase(int days) => days switch
    {
        1 => "يوم واحد",
        2 => "يومان",
        >= 3 and <= 10 => string.Create(CultureInfo.InvariantCulture, $"{days} أيام"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{days} يوماً"),
    };
}
