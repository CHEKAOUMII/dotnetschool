// Task 17 page contracts: the login dialog flow runs through a guarded
// command on LoginViewModel; the window only moves the unbindable PasswordBox
// value into the command.
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Xunit;

namespace Pencil2.App.Tests.Startup;

public sealed class LoginViewModelTests
{
    private const string Password = "Adm1n-passw0rd!";

    private static async Task<TestHost> CreateSignedInHostAsync()
    {
        TestHost host = new();
        await host.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        return host;
    }

    private static async Task ResetToTemporaryPasswordAsync(
        TestHost host, long userId, string temporaryPassword)
    {
        UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();
        UserAdminDto account = (await userAdmin.ListAsync()).Single(user => user.Id == userId);
        await userAdmin.ResetPasswordAsync(userId,
            new ResetUserPasswordRequest(temporaryPassword, account.Revision));
    }

    [Fact]
    public async Task TemporaryPasswordShowsTheChangeStepAndOnlyThenSucceeds()
    {
        using TestHost host = await CreateSignedInHostAsync();
        LoginService login = host.Services.GetRequiredService<LoginService>();
        LoginResult signedIn = await login.LoginAsync("admin", Password);
        Assert.True(signedIn.Succeeded);
        await ResetToTemporaryPasswordAsync(host, signedIn.User!.Id, "Temp-passw0rd!");

        LoginViewModel vm = new(login, remembered: null, new RecordingErrorSink())
        {
            Username = "admin",
        };
        int changeSteps = 0;
        bool succeeded = false;
        vm.PasswordChangeRequired += () => changeSteps++;
        vm.LoginSucceeded += () => succeeded = true;

        bool ok = await vm.LoginAsync(new LoginRequest("Temp-passw0rd!", RememberMe: false));

        Assert.False(ok);
        Assert.Equal(1, changeSteps);
        Assert.False(succeeded);
        Assert.Null(vm.ErrorMessage);

        bool changed = await vm.ChangePasswordAsync(
            new PasswordChangeRequest("Temp-passw0rd!", "New-passw0rd!", "New-passw0rd!"));

        Assert.True(changed);
        Assert.True(succeeded);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task LoginAsyncWithValidCredentialsRaisesSucceededAndRemembersTheUser()
    {
        using TestHost host = await CreateSignedInHostAsync();
        string rememberedPath = Path.Combine(host.DataDir, "login.json");
        RecordingErrorSink sink = new();
        LoginViewModel vm = new(
            host.Services.GetRequiredService<LoginService>(),
            new RememberedLogin(rememberedPath),
            sink)
        {
            Username = "admin",
        };
        bool succeeded = false;
        vm.LoginSucceeded += () => succeeded = true;

        bool ok = await vm.LoginAsync(new LoginRequest(Password, RememberMe: true));

        Assert.True(ok);
        Assert.True(succeeded);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal("admin", new RememberedLogin(rememberedPath).Load());
        Assert.False(vm.IsBusy);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task LoginAsyncWithBadPasswordRaisesFailedAndSetsErrorMessage()
    {
        using TestHost host = await CreateSignedInHostAsync();
        string rememberedPath = Path.Combine(host.DataDir, "login.json");
        LoginViewModel vm = new(
            host.Services.GetRequiredService<LoginService>(),
            new RememberedLogin(rememberedPath),
            new RecordingErrorSink())
        {
            Username = "admin",
        };
        bool failed = false;
        vm.LoginFailed += () => failed = true;

        bool ok = await vm.LoginAsync(new LoginRequest("wrong-password", RememberMe: true));

        Assert.False(ok);
        Assert.True(failed);
        Assert.False(string.IsNullOrEmpty(vm.ErrorMessage));
        Assert.Null(new RememberedLogin(rememberedPath).Load());
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task LoginCommandWithValidCredentialsSucceedsQuietly()
    {
        using TestHost host = await CreateSignedInHostAsync();
        RecordingErrorSink sink = new();
        LoginViewModel vm = new(
            host.Services.GetRequiredService<LoginService>(), remembered: null, sink)
        {
            Username = "admin",
        };
        bool succeeded = false;
        vm.LoginSucceeded += () => succeeded = true;

        await vm.LoginCommand.ExecuteAsync(new LoginRequest(Password, RememberMe: false));

        Assert.True(succeeded);
        Assert.Empty(sink.Reported);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void ConstructorPrefillsUsernameFromRememberedLogin()
    {
        string rememberedPath = Path.Combine(
            Path.GetTempPath(), "pencil2-login-" + Guid.NewGuid().ToString("N"), "login.json");
        new RememberedLogin(rememberedPath).Save("saved-user");
        try
        {
            using TestHost host = new();
            LoginViewModel vm = new(
                host.Services.GetRequiredService<LoginService>(),
                new RememberedLogin(rememberedPath),
                new RecordingErrorSink());

            Assert.Equal("saved-user", vm.Username);
            Assert.True(vm.RememberMe);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(rememberedPath)!, recursive: true);
        }
    }

    [Fact]
    public async Task LoginAsyncWhenServiceThrowsUnexpectedlyShowsTheGenericMessage()
    {
        TestHost host = await CreateSignedInHostAsync();
        RecordingErrorSink sink = new();
        LoginViewModel vm = new(
            host.Services.GetRequiredService<LoginService>(), remembered: null, sink)
        {
            Username = "admin",
        };
        bool failed = false;
        vm.LoginFailed += () => failed = true;
        host.Dispose();

        bool ok = await vm.LoginAsync(new LoginRequest(Password, RememberMe: false));

        Assert.False(ok);
        Assert.True(failed);
        Assert.Single(sink.Described);
        Assert.Equal(sink.Described[0].Message, vm.ErrorMessage);
        Assert.False(vm.IsBusy);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task LoginAndChangePasswordCancellationReturnFalseWithoutErrorMessageOrFailureEvents()
    {
        using TestHost host = await CreateSignedInHostAsync();
        LoginService login = host.Services.GetRequiredService<LoginService>();
        LoginResult signedIn = await login.LoginAsync("admin", Password);
        await ResetToTemporaryPasswordAsync(host, signedIn.User!.Id, "Temp-passw0rd!");

        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        CommandErrorSink sink = new(messages, localizer);
        LoginViewModel vm = new(login, remembered: null, sink)
        {
            Username = "admin",
        };
        bool loginFailed = false;
        bool passwordChangeFailed = false;
        vm.LoginFailed += () => loginFailed = true;
        vm.PasswordChangeFailed += () => passwordChangeFailed = true;

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        bool loginOk = await vm.LoginAsync(new LoginRequest("Temp-passw0rd!", RememberMe: false), cts.Token);
        Assert.False(loginOk);
        Assert.False(loginFailed);
        Assert.Null(vm.ErrorMessage);

        // Advance into the temporary-password step with a live token, then cancel ChangePasswordAsync.
        Assert.False(await vm.LoginAsync(new LoginRequest("Temp-passw0rd!", RememberMe: false)));
        bool changeOk = await vm.ChangePasswordAsync(
            new PasswordChangeRequest("Temp-passw0rd!", "New-passw0rd!", "New-passw0rd!"),
            cts.Token);

        Assert.False(changeOk);
        Assert.False(passwordChangeFailed);
        Assert.Null(vm.ErrorMessage);
    }
}
