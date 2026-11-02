// D-RF1 guard: a page must declare every unavailable port its view-model needs,
// and the composition must not carry an unavailable port that no page accounts for.
// The walk is deliberately shallow: the view-model constructor plus one level of
// concrete service constructors. Interface parameters are the ports themselves and
// are not expanded, because some (IStudentCardQuery) degrade gracefully.

using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Profile;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.App.Tests.Architecture;

public sealed class ModuleAvailabilityDriftTests
{
    /// <summary>
    /// Ports that do not hide a page: the export is an optional action on
    /// students-status, and the two profile stores have no shipped page yet.
    /// </summary>
    private static readonly HashSet<Type> NotPageGating =
    [
        typeof(IStudentStatusExcelExporter),
        typeof(IOrientationRepository),
        typeof(IStageTransitionRepository),
    ];

    /// <summary>
    /// Ports a specific page uses optionally. absence-daily falls back to every slot when
    /// the timetable is unavailable (DailyAbsencesViewModel.GetScheduledSlotsAsync), so
    /// ITimetableQuery must not hide it, while it still gates the timetable page.
    /// </summary>
    private static readonly Dictionary<string, Type[]> OptionalPortsByPage = new(StringComparer.Ordinal)
    {
        ["absence-daily"] = [typeof(Pencil2.App.Timetable.ITimetableQuery)],
    };

    [Fact]
    public void EveryPageDeclaresExactlyTheUnavailablePortsItsViewModelNeeds()
    {
        using TestHost host = new();
        HashSet<Type> unavailable = UnavailablePorts(host);
        List<string> offenders = [];
        foreach (PageViewEntry page in PageRegistrations.All)
        {
            HashSet<Type> reachable = ConstructorTypes(page.ViewModelType, depth: 1);
            Type[] optional = OptionalPortsByPage.GetValueOrDefault(page.PageId, []);
            HashSet<Type> expected = [.. reachable
                .Where(type => unavailable.Contains(type)
                    && !NotPageGating.Contains(type)
                    && !optional.Contains(type))];
            HashSet<Type> declared = [.. page.RequiredPorts];
            if (!expected.SetEquals(declared))
            {
                offenders.Add(
                    $"{page.PageId}: expected [{Names(expected)}], declared [{Names(declared)}]");
            }
        }

        Assert.True(
            offenders.Count == 0,
            "RequiredPorts must match the unavailable ports reachable from each page view-model:"
                + Environment.NewLine + string.Join(Environment.NewLine, offenders));
        Assert.True(
            PageRegistrations.All.Sum(page => page.RequiredPorts.Count) >= 4,
            "The drift walk found fewer required ports than the shipped dead pages; it may be vacuous.");
    }

    [Fact]
    public void EveryUnavailablePortInTheCompositionIsDeclaredOrAllowlisted()
    {
        using TestHost host = new();
        HashSet<Type> unavailable = UnavailablePorts(host);
        HashSet<Type> declared = [.. PageRegistrations.All.SelectMany(page => page.RequiredPorts)];

        string[] unaccounted = [.. unavailable
            .Except(declared)
            .Except(NotPageGating)
            .Select(type => type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)];
        string[] staleAllowlist = [.. NotPageGating
            .Except(unavailable)
            .Select(type => type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)];

        Assert.True(
            unaccounted.Length == 0,
            "Add these unavailable ports to a page's RequiredPorts or to the allowlist: "
                + string.Join(", ", unaccounted));
        Assert.True(
            staleAllowlist.Length == 0,
            "Remove these allowlist entries (the port is now available or no longer registered): "
                + string.Join(", ", staleAllowlist));
        Assert.True(
            unavailable.Count >= 6,
            $"Expected the composition to expose every dead port; found {unavailable.Count}.");
    }

    private static HashSet<Type> UnavailablePorts(TestHost host)
    {
        HashSet<Type> ports = [];
        foreach (ServiceDescriptor descriptor in host.Registrations)
        {
            if (descriptor.ServiceType.IsInterface
                && descriptor.Lifetime == ServiceLifetime.Singleton
                && host.Services.GetService(descriptor.ServiceType) is UnavailablePort)
            {
                ports.Add(descriptor.ServiceType);
            }
        }

        return ports;
    }

    private static HashSet<Type> ConstructorTypes(Type type, int depth)
    {
        HashSet<Type> types = [];
        foreach (ConstructorInfo constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        {
            foreach (ParameterInfo parameter in constructor.GetParameters())
            {
                Type parameterType = parameter.ParameterType;
                if (!types.Add(parameterType))
                {
                    continue;
                }

                if (depth > 0
                    && parameterType.IsClass
                    && parameterType != typeof(string)
                    && parameterType.Namespace?.StartsWith("Pencil2.", StringComparison.Ordinal) == true)
                {
                    types.UnionWith(ConstructorTypes(parameterType, depth - 1));
                }
            }
        }

        return types;
    }

    private static string Names(IEnumerable<Type> types) =>
        string.Join(", ", types.Select(type => type.Name).OrderBy(name => name, StringComparer.Ordinal));
}
