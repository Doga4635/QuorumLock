using Application.Common;
using Domain.Exceptions;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;

namespace Api.Middleware;

internal sealed class ApiExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        var result = exception switch
        {
            ValidationException validation => Results.ValidationProblem(validation.Errors
                .GroupBy(error => error.PropertyName)
                .ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage).ToArray())),
            ResourceNotFoundException => Results.Problem(statusCode: 404, detail: exception.Message),
            UseCaseConflictException or DomainRuleException => Results.Problem(statusCode: 409, detail: exception.Message),
            UnauthorizedAccessException => Results.Problem(statusCode: 403),
            BadHttpRequestException badRequest => Results.Problem(statusCode: badRequest.StatusCode),
            _ => null
        };

        if (result is null)
            return false;

        await result.ExecuteAsync(context);
        return true;
    }
}
