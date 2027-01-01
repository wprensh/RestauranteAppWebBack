using Microsoft.AspNetCore.Mvc;
using RestauranteApp.Domain.Common;

namespace RestauranteApp.Api.Http;

internal static class ResultHttp
{
    public static IResult ToHttp<T>(this Result<T> result) => result.IsSuccess
        ? typeof(T) == typeof(Unit) ? Results.NoContent() : Results.Ok(result.Value)
        : result.Error!.ToProblem();

    public static IResult ToCreated<T>(this Result<T> result) => result.IsSuccess
        ? Results.Json(new { id = result.Value }, statusCode: StatusCodes.Status201Created)
        : result.Error!.ToProblem();

    public static IResult ToProblem(this Error error)
    {
        var status = error.Type switch
        {
            ErrorType.Validation => StatusCodes.Status400BadRequest,
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            ErrorType.Unauthorized => StatusCodes.Status401Unauthorized,
            ErrorType.Forbidden => StatusCodes.Status403Forbidden,
            _ => StatusCodes.Status500InternalServerError
        };
        var problem = new ProblemDetails { Status = status, Title = error.Message };
        problem.Extensions["code"] = error.Code;
        if (error.Fields is not null) problem.Extensions["errors"] = error.Fields;
        return Results.Problem(problem);
    }
}
