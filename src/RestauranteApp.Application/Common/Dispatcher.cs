using System.Collections.Concurrent;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Common;

namespace RestauranteApp.Application.Common;

/// <summary>Despachador CQRS propio: valida con FluentValidation y ejecuta el manejador.</summary>
internal sealed class Dispatcher(IServiceProvider services) : IDispatcher
{
    private static readonly ConcurrentDictionary<Type, object> Invokers = new();

    public Task<Result<TResponse>> Send<TResponse>(IRequest<TResponse> request, CancellationToken ct)
    {
        var invoker = (IInvoker<TResponse>)Invokers.GetOrAdd(request.GetType(), static (type, response) =>
            Activator.CreateInstance(typeof(Invoker<,>).MakeGenericType(type, response))!, typeof(TResponse));
        return invoker.Invoke(request, services, ct);
    }

    private interface IInvoker<TResponse>
    {
        Task<Result<TResponse>> Invoke(IRequest<TResponse> request, IServiceProvider services, CancellationToken ct);
    }

    private sealed class Invoker<TRequest, TResponse> : IInvoker<TResponse> where TRequest : IRequest<TResponse>
    {
        public async Task<Result<TResponse>> Invoke(
            IRequest<TResponse> request, IServiceProvider services, CancellationToken ct)
        {
            var typed = (TRequest)request;
            foreach (var validator in services.GetServices<IValidator<TRequest>>())
            {
                var result = await validator.ValidateAsync(typed, ct);
                if (result.IsValid) continue;
                var fields = result.Errors
                    .GroupBy(e => char.ToLowerInvariant(e.PropertyName[0]) + e.PropertyName[1..])
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
                return new Error(ErrorType.Validation, "datos_invalidos", "Revisa los datos enviados.", fields);
            }
            return await services.GetRequiredService<IRequestHandler<TRequest, TResponse>>().Handle(typed, ct);
        }
    }
}
