using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace JobPilot.Api.Services;

/// <summary>Turns "daily AI limit reached" into a 429 Too Many Requests answer with a readable message.</summary>
public class AiLimitExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not AiLimitReachedException ex) return;
        context.Result = new ObjectResult(new ProblemDetails { Title = ex.Message, Status = StatusCodes.Status429TooManyRequests })
        {
            StatusCode = StatusCodes.Status429TooManyRequests,
        };
        context.ExceptionHandled = true;
    }
}
