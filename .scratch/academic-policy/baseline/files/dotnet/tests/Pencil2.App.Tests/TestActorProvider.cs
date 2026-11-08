using Pencil2.Application.Auth;
using Pencil2.Domain.Grading;

namespace Pencil2.App.Tests;

/// <summary>Fixed actor for view-model tests that need a signed-in, writable session.</summary>
internal sealed class TestActorProvider(ActorContext actor) : IActorProvider
{
    public ActorContext Current { get; } = actor;

    public static TestActorProvider Admin(string cycleCode = CycleCodes.Collegial) =>
        new(new ActorContext(1, cycleCode, new HashSet<string> { Roles.Admin }));

    public static TestActorProvider Writer(string cycleCode = CycleCodes.Collegial) =>
        new(new ActorContext(2, cycleCode, new HashSet<string> { Roles.Teacher }));
}
