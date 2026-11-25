using Pencil2.Application.Auth;

namespace Pencil2.Application.Tests.Auth;

/// <summary>Fixed session actor for service tests that do not exercise the session.</summary>
public sealed class StubActorProvider(ActorContext actor) : IActorProvider
{
    public ActorContext Current { get; } = actor;
}
