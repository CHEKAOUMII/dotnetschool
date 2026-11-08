using Pencil2.App.Common.Mvvm;
using Pencil2.App.Settings;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.App.Tests.Settings;

public sealed class SetupViewModelTests
{
    private sealed class StubFirstRunSetup : IFirstRunSetup
    {
        public Task<bool> IsSetupRequiredAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task CreateInitialAdminAsync(string name, string email, string password, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new BusinessRuleException("اسم المدير مطلوب");
            }

            if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
            {
                throw new BusinessRuleException("كلمة المرور مطلوبة (8 أحرف على الأقل)");
            }

            return Task.CompletedTask;
        }

        public Task<string> GenerateRecoveryKeyAsync(CancellationToken ct = default) => Task.FromResult("REC-KEY");

        public Task ConfirmRecoveryKeySavedAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubPrompts : IUserPrompts
    {
        public List<string> Toasts { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false) => Toasts.Add(message);
    }

    [Fact]
    public async Task CreateAdminAsyncWithShortPasswordReportsBusinessRuleExceptionToSink()
    {
        var setup = new StubFirstRunSetup();
        var prompts = new StubPrompts();
        var sink = new RecordingErrorSink();
        var vm = new SetupViewModel(setup, prompts, sink)
        {
            AdminName = "admin",
            AdminPassword = "short",
        };

        await vm.CheckRequiredAsync();
        Assert.Equal(SetupStep.CreateAdmin, vm.Step);

        await vm.CreateAdminAsync();

        Assert.Single(sink.Reported);
        var reported = Assert.IsType<BusinessRuleException>(sink.Reported[0]);
        Assert.Equal("كلمة المرور مطلوبة (8 أحرف على الأقل)", reported.Message);
        Assert.Equal(SetupStep.CreateAdmin, vm.Step);
        Assert.False(vm.IsBusy);
    }
}
