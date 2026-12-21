using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Infrastructure;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class BoundaryAndEndpointPolicyTests
{
    [Fact]
    public void GarageAssemblies_NeverReferenceRetailMerchantOrLicensing()
    {
        Assembly[] garageAssemblies =
        [
            typeof(Workshop).Assembly,
            typeof(Application.DependencyInjection).Assembly,
            typeof(Infrastructure.DependencyInjection).Assembly,
            typeof(AuthController).Assembly,
        ];

        foreach (var assembly in garageAssemblies)
        {
            var referenced = assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
            Assert.DoesNotContain(referenced, name => name.Contains("Retail", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(referenced, name => name.Contains("Licensing", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(referenced, name => name.Contains("Merchant", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void DomainAssembly_HasNoFrameworkOrOuterLayerReferences()
    {
        var referenced = typeof(Workshop).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain(referenced, name => name.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referenced, name => name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referenced, name => name.StartsWith("Sankrav.Garage.", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EveryControllerAction_DeclaresExplicitAccessPolicy()
    {
        var controllers = typeof(AuthController).Assembly
            .GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t))
            .ToArray();

        Assert.NotEmpty(controllers);

        var undeclared = new List<string>();
        foreach (var controller in controllers)
        {
            var classDeclared = controller.GetCustomAttributes(inherit: true).OfType<IEndpointAccessDeclaration>().Any();
            var actions = controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName);

            foreach (var action in actions)
            {
                var actionDeclared = action.GetCustomAttributes(inherit: true).OfType<IEndpointAccessDeclaration>().Any();
                if (!classDeclared && !actionDeclared)
                {
                    undeclared.Add($"{controller.Name}.{action.Name}");
                }
            }
        }

        Assert.Empty(undeclared);
    }
}
