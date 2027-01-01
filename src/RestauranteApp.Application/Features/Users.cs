using FluentValidation;
using Microsoft.EntityFrameworkCore;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Application.Features.Auth;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Application.Features.Users;

public sealed record UserDto(Guid Id, string Name, string Email, UserRole Role, bool IsActive);
public sealed record ListUsers : IRequest<List<UserDto>>;
public sealed record CreateUser(string Name, string Email, string Password, UserRole Role) : IRequest<UserDto>;
public sealed record UpdateUser(Guid Id, string Name, UserRole Role, bool IsActive) : IRequest<UserDto>;
public sealed record ResetPassword(Guid Id, string Password) : IRequest<Unit>;

internal sealed class CreateUserValidator : AbstractValidator<CreateUser>
{
    public CreateUserValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Escribe el nombre.").MaximumLength(120);
        RuleFor(x => x.Email).NotEmpty().EmailAddress().WithMessage("Escribe un correo válido.").MaximumLength(200);
        RuleFor(x => x.Password).StrongPassword();
        RuleFor(x => x.Role).IsInEnum();
    }
}

internal sealed class UpdateUserValidator : AbstractValidator<UpdateUser>
{
    public UpdateUserValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Escribe el nombre.").MaximumLength(120);
        RuleFor(x => x.Role).IsInEnum();
    }
}

internal sealed class ResetPasswordValidator : AbstractValidator<ResetPassword>
{
    public ResetPasswordValidator() => RuleFor(x => x.Password).StrongPassword();
}

internal sealed class ListUsersHandler(IAppDbContext db) : IRequestHandler<ListUsers, List<UserDto>>
{
    public async Task<Result<List<UserDto>>> Handle(ListUsers request, CancellationToken ct) =>
        await db.Users.AsNoTracking().OrderBy(u => u.Name)
            .Select(u => new UserDto(u.Id, u.Name, u.Email, u.Role, u.IsActive)).ToListAsync(ct);
}

internal sealed class CreateUserHandler(IAppDbContext db, IPasswordService passwords, TimeProvider clock)
    : IRequestHandler<CreateUser, UserDto>
{
    public async Task<Result<UserDto>> Handle(CreateUser request, CancellationToken ct)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            return Error.Conflict("correo_en_uso", "Ya hay un usuario con ese correo.");
        var user = new User { Name = request.Name.Trim(), Email = email, Role = request.Role, CreatedAt = clock.GetUtcNow() };
        user.PasswordHash = passwords.Hash(request.Password);
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return new UserDto(user.Id, user.Name, user.Email, user.Role, user.IsActive);
    }
}

internal sealed class UpdateUserHandler(IAppDbContext db, ICurrentUser me, TimeProvider clock)
    : IRequestHandler<UpdateUser, UserDto>
{
    public async Task<Result<UserDto>> Handle(UpdateUser request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.Id, ct);
        if (user is null) return Error.NotFound("El usuario");
        if (user.Id == me.Id && (request.Role != UserRole.Admin || !request.IsActive))
            return Error.Conflict("propio_acceso", "No puedes quitarte tu propio acceso de administrador.");
        user.Name = request.Name.Trim();
        user.Role = request.Role;
        user.IsActive = request.IsActive;
        await db.SaveChangesAsync(ct);
        if (!user.IsActive) await RevokeAsync(db, user.Id, clock.GetUtcNow(), ct);
        return new UserDto(user.Id, user.Name, user.Email, user.Role, user.IsActive);
    }

    internal static Task RevokeAsync(IAppDbContext db, Guid userId, DateTimeOffset now, CancellationToken ct) =>
        db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
}

internal sealed class ResetPasswordHandler(IAppDbContext db, IPasswordService passwords, TimeProvider clock)
    : IRequestHandler<ResetPassword, Unit>
{
    public async Task<Result<Unit>> Handle(ResetPassword request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.Id, ct);
        if (user is null) return Error.NotFound("El usuario");
        user.PasswordHash = passwords.Hash(request.Password);
        user.RegisterSuccessfulLogin();
        await db.SaveChangesAsync(ct);
        await UpdateUserHandler.RevokeAsync(db, user.Id, clock.GetUtcNow(), ct);
        return Unit.Value;
    }
}
