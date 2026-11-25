using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Serilog;

namespace Pencil2.App.Startup;

internal static class StartupRecovery
{
    internal static bool IsSwitch(string argument) =>
        string.Equals(argument, "--restore-backup", StringComparison.OrdinalIgnoreCase);

    internal static void ShowInUse(ILocalizer localizer)
    {
        Log.Warning("Portable backup restore refused because another Pencil2 instance is using the data directory");
        Show(localizer, localizer.GetString("Backup.RestoreInUse"), MessageBoxImage.Warning);
    }

    internal static async Task<int> RunAsync(IServiceProvider services)
    {
        ILocalizer localizer = services.GetRequiredService<ILocalizer>();
        Pencil2Options options = services.GetRequiredService<Pencil2Options>();
        if (!options.EncryptionEnabled)
        {
            Show(localizer, localizer.GetString("Backup.RestoreRequiresEncryption"), MessageBoxImage.Warning);
            return 1;
        }

        string? backupPath = SelectBackup(localizer, options.DbPath);
        if (backupPath is null ||
            !await services.GetRequiredService<StartupCoordinator>()
                .UnlockAsync(error => PromptForDestinationRecoveryAsync(localizer, error)).ConfigureAwait(true))
        {
            return 2;
        }

        string? recoveryKey = await services.GetRequiredService<IRecoveryKeyPrompt>()
            .PromptAsync(backupPath).ConfigureAwait(true);
        return recoveryKey is null ? 2 : await RestoreAsync(services, localizer, backupPath, recoveryKey).ConfigureAwait(true);
    }

    private static Task<UnlockAttempt?> PromptForDestinationRecoveryAsync(ILocalizer localizer, string? error)
    {
        string messageKey = error is null ? "Backup.DestinationRecoveryKeyMessage" : "Backup.DestinationRecoveryKeyRejected";
        var window = new RecoveryKeyWindow(localizer, localizer.GetString(messageKey));
        UnlockAttempt? attempt = window.ShowDialog() == true && window.RecoveryKey is { } key
            ? new UnlockAttempt(UnlockMode.RecoveryKey, key)
            : null;
        return Task.FromResult(attempt);
    }

    private static string? SelectBackup(ILocalizer localizer, string destination)
    {
        var picker = new OpenFileDialog
        {
            Title = localizer.GetString("Backup.RestoreTitle"),
            Filter = localizer.GetString("Backup.RestoreFileFilter"),
            CheckFileExists = true,
        };
        if (picker.ShowDialog() != true)
        {
            return null;
        }

        string message = localizer.GetString("Backup.RestoreConfirm", Path.GetFileName(picker.FileName), Path.GetFullPath(destination));
        MessageBoxResult selected = MessageBox.Show(message, picker.Title, MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        return selected == MessageBoxResult.Yes ? picker.FileName : null;
    }

    private static async Task<int> RestoreAsync(
        IServiceProvider services, ILocalizer localizer, string backupPath, string recoveryKey)
    {
        EncryptedBackupService backup = services.GetRequiredService<EncryptedBackupService>();
        DatabaseKeyManager keys = services.GetRequiredService<DatabaseKeyManager>();
        try
        {
            await RestoreProgressWindow.RunAsync(localizer,
                ct => backup.RestorePortableBackupAsync(backupPath, recoveryKey, keys, ct)).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return 2;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            string? message = FormatRestoreFailureMessage(ex, localizer, Log.Logger, CommandErrorSink.NewErrorId);
            if (message is null)
            {
                return 2;
            }

            Show(localizer, message, MessageBoxImage.Error);
            return 1;
        }

        Show(localizer, localizer.GetString("Backup.RestoreSucceeded"), MessageBoxImage.Information);
        return 0;
    }

    internal static string? FormatRestoreFailureMessage(
        Exception failure,
        ILocalizer localizer,
        Serilog.ILogger logger,
        Func<string> newErrorId)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(newErrorId);

        if (failure is KeyUnlockException kue)
        {
            logger.Warning(kue, "Portable backup restore key unlock failed ({UnlockCode})", kue.Code);
            (string key, string fallback) = kue.Code switch
            {
                "MALFORMED_RECOVERY_KEY" =>
                    ("Unlock.MalformedRecoveryKey", "صيغة مفتاح الاسترداد غير صحيحة."),
                "KEY_FILE_CORRUPT" =>
                    ("Unlock.KeyFileCorrupt", "ملف مفاتيح التشفير تالف ولا يمكن فتح قاعدة البيانات."),
                "RECOVERY_NOT_CONFIRMED" =>
                    ("Unlock.RecoveryNotConfirmed", "مفتاح الاسترداد هذا لم يتم تأكيد حفظه بعد؛ استخدم المفتاح السابق المؤكد."),
                _ =>
                    ("Unlock.WrongRecoveryKey", "مفتاح الاسترداد غير صحيح."),
            };

            return localizer.TryGetString(key, out string localized) ? localized : fallback;
        }

        UserError error = ErrorPresenter.Present(failure, localizer, logger, newErrorId);
        if (error.Kind == ErrorKind.Cancelled)
        {
            return null;
        }

        if (error.Kind == ErrorKind.Expected || error.ErrorId is null)
        {
            return error.Message;
        }

        string header = localizer.GetString("Backup.RestoreFailed", error.ErrorId);
        return error.Kind == ErrorKind.Known
            ? $"{header}\n{error.Message}"
            : header;
    }

    private static void Show(ILocalizer localizer, string message, MessageBoxImage icon) =>
        MessageBox.Show(message, localizer.GetString("Backup.RestoreTitle"), MessageBoxButton.OK,
            icon, MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
}
