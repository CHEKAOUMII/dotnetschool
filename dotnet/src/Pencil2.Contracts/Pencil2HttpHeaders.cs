namespace Pencil2.Contracts;

/// <summary>Shared HTTP header names used across Pencil2 API requests and responses.</summary>
public static class Pencil2HttpHeaders
{
    public const string SchoolCode = "X-School-Code";
    public const string OfficeBinding = "X-Office-Binding";
    public const string SyntheticTenantVersion = "0.3.0";
    public const string SessionToken = "X-Session-Token";
    public const string CycleCode = "X-Cycle-Code";
    public const string SchoolYear = "X-School-Year";
    public const string OperationId = "X-Operation-Id";
    public const string AppVersion = "X-App-Version";
    public const string AppMinVersion = "X-App-Min-Version";
    public const string ConfigVersion = "X-Config-Version";
}
