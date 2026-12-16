using Notification.Domain.SeedWork;

namespace Notification.Domain.UnitTests;

/// <summary>
/// Guards the architecture rule that the domain depends on nothing but the base class library and the DDD shared
/// kernel (Mehedi.Core.SharedKernel, which has no dependencies of its own).
/// </summary>
public class DomainDependencyTests
{
    private static readonly System.Reflection.Assembly Domain = typeof(DomainException).Assembly;

    [Fact]
    public void The_domain_references_only_the_base_class_library_and_the_core_shared_kernel()
    {
        var references = Domain.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        // System.* / netstandard / mscorlib are the BCL; anything else is a package or project reference.
        var outsiders = references.Where(name =>
            !name.StartsWith("System", StringComparison.Ordinal) &&
            name is not ("netstandard" or "mscorlib" or "Microsoft.CSharp"));

        Assert.Equal(["Mehedi.Core.SharedKernel"], outsiders);
    }

    [Fact]
    public void No_type_in_the_domain_implements_a_mediator_or_event_bus_interface()
    {
        // Mehedi.Core.SharedKernel's own interfaces (IAggregateRoot, IDomainEvent, IEntity) are allowed.
        var leaking = Domain.GetTypes()
            .Where(type => type.GetInterfaces().Any(i =>
                i.Namespace is not null &&
                !i.Namespace.StartsWith("Mehedi.Core.SharedKernel", StringComparison.Ordinal) &&
                (i.Namespace.StartsWith("Mehedi", StringComparison.Ordinal) ||
                 i.Namespace.StartsWith("MediatR", StringComparison.Ordinal))))
            .Select(type => type.FullName);

        Assert.Empty(leaking);
    }
}
