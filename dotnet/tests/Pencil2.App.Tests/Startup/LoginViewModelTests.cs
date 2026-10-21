// Task 17 page contracts: the login dialog flow runs through a guarded
// command on LoginViewModel; the window only moves the unbindable PasswordBox
// value into the command.
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.App.Tests.Startup;

public sealed class LoginViewModelTests
{
    private const string Password = "Adm1n-passw0rd!";

    private sealed class RecordingErrorSink : ICommandErrorSink
    {
        public List<Exception> Reported { get; } = [];

        public void Report(Exception exception) => Reported.Add(exception);
    }

    private static async Task<TestHost> CreateSignedInHostAsync()
    {
        TestHost host = new();
        await host.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        return host;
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
        Assert.Equal("حدث خطأ غير متوقع", vm.ErrorMessage);
        Assert.False(vm.IsBusy);
        Assert.Empty(sink.Reported);
    }
}
