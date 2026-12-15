using System.IO;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Settings;

/// <summary>
/// M17 plus ADR 0004: passwords are PasswordBoxes (never bound text), the page
/// is right-to-left, the directory is searchable, every account action is
/// visibly present, and no per-user cycle-assignment controls remain.
/// </summary>
public sealed class UsersAdminViewXamlTests
{
    private static string ReadView() => File.ReadAllText(Path.Combine(
        SolutionPaths.Root, "src", "Pencil2.App", "Settings", "Views", "UsersAdminView.xaml"));

    [Fact]
    public void PasswordFieldIsAPasswordBox()
    {
        string xaml = ReadView();

        Assert.Contains("<PasswordBox x:Name=\"NewPasswordBox\"", xaml, StringComparison.Ordinal);
        Assert.Contains("<PasswordBox x:Name=\"ResetPasswordBox\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"{Binding NewPassword", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"{Binding ResetPassword", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void PageIsRightToLeftWithArabicDirectoryAndSearch()
    {
        string xaml = ReadView();

        Assert.Contains("FlowDirection=\"RightToLeft\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding SearchText, UpdateSourceTrigger=PropertyChanged}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Binding=\"{Binding RoleLabel}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Binding=\"{Binding StatusLabel}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Binding=\"{Binding MustChangePassword, Mode=OneWay}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Binding=\"{Binding LastLoginAt}\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryAccountActionIsPresentAndNoCycleAssignmentRemains()
    {
        string xaml = ReadView();

        foreach (string action in new[]
        {
            "إضافة مستخدم", "تعديل المعلومات", "تغيير الدور", "إعادة تعيين كلمة المرور",
            "تعطيل الحساب", "تفعيل الحساب", "إنهاء جميع الجلسات", "سجل العمليات",
        })
        {
            Assert.Contains(action, xaml, StringComparison.Ordinal);
        }

        foreach (string binding in new[]
        {
            "SaveProfileCommand", "ChangeRoleCommand", "ResetPasswordCommand",
            "DisableCommand", "ReactivateCommand", "RevokeSessionsCommand", "LoadHistoryCommand",
        })
        {
            Assert.Contains(binding, xaml, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("CycleAccess", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("الأسلاك", xaml, StringComparison.Ordinal);
    }
}
