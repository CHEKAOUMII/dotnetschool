namespace Pencil2.Application.Auth;

/// <summary>Reports when a destination switch is preparing and new scoped work must wait.</summary>
public interface ISessionSwitchGate
{
    bool IsPreparing { get; }
}
