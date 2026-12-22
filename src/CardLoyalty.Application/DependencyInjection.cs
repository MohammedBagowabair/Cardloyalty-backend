using CardLoyalty.Application.Common.Behaviors;
using CardLoyalty.Application.Common.Security;
using Microsoft.Extensions.DependencyInjection;

namespace CardLoyalty.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
            cfg.AddOpenBehavior(typeof(AuditBehavior<,>));
        });

        services.AddValidatorsFromAssembly(assembly, includeInternalTypes: true);
        services.AddScoped<IBusinessAccessService, BusinessAccessService>();

        return services;
    }
}
