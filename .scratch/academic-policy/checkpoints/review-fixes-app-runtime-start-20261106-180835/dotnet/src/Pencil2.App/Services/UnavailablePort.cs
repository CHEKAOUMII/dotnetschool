// Fail-closed stand-in for ports whose persistence adapter has not been built yet.
// Every call faults with ModuleNotAvailableException (never returns fake data), so
// pages for unfinished modules open and show an error instead of crashing the host
// at DI resolution. Remove an entry from AppComposition as its adapter lands.
using System.Reflection;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services;

public sealed class ModuleNotAvailableException : UserFacingException
{
    public ModuleNotAvailableException(string port)
        : base($"الوحدة غير متاحة بعد: {port} (لم يتم تنفيذ طبقة البيانات).")
    {
        Port = port;
    }

    public string Port { get; }

    public override string? Code => "MODULE_NOT_AVAILABLE";
}

public class UnavailablePort : DispatchProxy
{
    private static readonly MethodInfo FromExceptionGeneric = typeof(Task).GetMethods()
        .First(m => m.Name == nameof(Task.FromException) && m.IsGenericMethodDefinition);

    private string _portName = string.Empty;

    public static T Create<T>()
        where T : class
    {
        T proxy = DispatchProxy.Create<T, UnavailablePort>();
        ((UnavailablePort)(object)proxy)._portName = typeof(T).Name;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ModuleNotAvailableException error = new(_portName);
        Type returnType = targetMethod?.ReturnType ?? typeof(void);
        if (returnType == typeof(Task))
        {
            return Task.FromException(error);
        }

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            return FromExceptionGeneric.MakeGenericMethod(returnType.GetGenericArguments()[0]).Invoke(null, [error]);
        }

        throw error;
    }
}
