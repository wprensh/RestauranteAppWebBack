namespace RestauranteApp.Domain.Common;

/// <summary>Marca las entidades que pertenecen a un restaurante. El DbContext las filtra y sella.</summary>
public interface IMustHaveTenant
{
    Guid TenantId { get; set; }
}

public abstract class Entity
{
    // uuid v7: ordenado por tiempo, mejor localidad en los índices.
    public Guid Id { get; init; } = Guid.CreateVersion7();
}

public abstract class TenantEntity : Entity, IMustHaveTenant
{
    public Guid TenantId { get; set; }
}

public enum ErrorType { Validation, NotFound, Conflict, Unauthorized, Forbidden }

public sealed record Error(
    ErrorType Type, string Code, string Message, IReadOnlyDictionary<string, string[]>? Fields = null)
{
    public static Error NotFound(string what) => new(ErrorType.NotFound, "no_encontrado", $"{what} no existe.");
    public static Error Conflict(string code, string message) => new(ErrorType.Conflict, code, message);
    public static Error Forbidden(string message) => new(ErrorType.Forbidden, "sin_permiso", message);
    public static Error Unauthorized(string message) => new(ErrorType.Unauthorized, "no_autenticado", message);
    public static Error Invalid(string code, string message) => new(ErrorType.Validation, code, message);
}

public readonly record struct Unit
{
    public static readonly Unit Value = new();
}

public sealed class Result<T>
{
    private readonly T? _value;

    private Result(T value) => _value = value;
    private Result(Error error) => Error = error;

    public Error? Error { get; }
    public bool IsSuccess => Error is null;
    public T Value => IsSuccess ? _value! : throw new InvalidOperationException("El resultado es un error.");

    public static implicit operator Result<T>(T value) => new(value);
    public static implicit operator Result<T>(Error error) => new(error);
}
