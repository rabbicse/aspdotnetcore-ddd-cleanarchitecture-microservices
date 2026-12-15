using System.Reflection;
using KYC.Domain.Aggregates.CustomerAggregate;

namespace KYC.Domain.UnitTests;

/// <summary>Guards the architecture rule that the domain depends on nothing but the base class library.</summary>
public class DomainDependencyTests
{
    [Fact]
    public void The_domain_references_only_the_base_class_library()
    {
        var domain = typeof(Customer).Assembly;

        var references = domain.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        // System.* / netstandard / mscorlib are the BCL; anything else is a package or project reference.
        var outsiders = references.Where(name =>
            !name.StartsWith("System", StringComparison.Ordinal) &&
            name is not ("netstandard" or "mscorlib" or "Microsoft.CSharp"));

        Assert.Empty(outsiders);
    }

    [Fact]
    public void No_type_in_the_domain_is_a_mediator_notification()
    {
        var domainTypes = typeof(Customer).Assembly.GetTypes();

        var leaking = domainTypes
            .Where(type => type.GetInterfaces().Any(i => i.Namespace is "MediatR" or "Mehedi.Mediator"))
            .Select(type => type.FullName);

        Assert.Empty(leaking);
    }
}
