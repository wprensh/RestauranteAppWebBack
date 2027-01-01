using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Application.Common;

namespace RestauranteApp.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<IDispatcher, Dispatcher>();
        services.AddScoped<Features.Orders.OrderAccess>();
        services.AddScoped<Features.Cash.CashTotals>();
        services.AddScoped<Features.Inventory.RecipeStock>();
        Type[] open = [typeof(IRequestHandler<,>), typeof(IValidator<>)];
        foreach (var type in typeof(DependencyInjection).Assembly.GetTypes()
                     .Where(t => t is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false }))
        foreach (var contract in type.GetInterfaces()
                     .Where(i => i.IsGenericType && open.Contains(i.GetGenericTypeDefinition())))
            services.AddScoped(contract, type);
        return services;
    }
}
