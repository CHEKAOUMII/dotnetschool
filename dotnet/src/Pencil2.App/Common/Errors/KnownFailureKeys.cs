namespace Pencil2.App.Common.Errors;

public static class KnownFailureKeys
{
    public const string Reference = "Error.Reference";
    public const string Fatal = "Error.Fatal";
    public const string StartupFailed = "Error.StartupFailed";
    public const string DatabaseBusy = "Error.DatabaseBusy";
    public const string DatabaseReadOnly = "Error.DatabaseReadOnly";
    public const string DatabaseDamaged = "Error.DatabaseDamaged";
    public const string DiskFull = "Error.DiskFull";
    public const string DuplicateRecord = "Error.DuplicateRecord";
    public const string RelatedRecordConflict = "Error.RelatedRecordConflict";
    public const string InvalidData = "Error.InvalidData";
    public const string ConcurrentChange = "Error.ConcurrentChange";
    public const string FileInUse = "Error.FileInUse";
    public const string FileAccessDenied = "Error.FileAccessDenied";
    public const string FileNotFound = "Error.FileNotFound";
    public const string PrintFailed = "Error.PrintFailed";
    public const string ServerConnectionFailed = "Error.ServerConnectionFailed";
    public const string ServerTimeout = "Error.ServerTimeout";
    public const string ServerUnavailable = "Error.ServerUnavailable";
    public const string DialogErrorTitle = "Dialog.ErrorTitle";
    public const string DialogWarningTitle = "Dialog.WarningTitle";
}
