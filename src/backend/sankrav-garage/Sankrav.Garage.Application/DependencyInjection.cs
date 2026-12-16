using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace Sankrav.Garage.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddGarageApplication(this IServiceCollection services)
    {
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, includeInternalTypes: true);
        return services;
    }
}
