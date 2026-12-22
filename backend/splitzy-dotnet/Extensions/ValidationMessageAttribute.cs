using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using splitzy_dotnet.DTO;

namespace splitzy_dotnet.Extensions
{
    /// <summary>
    /// Answers an invalid request body with <c>{ success: false, message }</c>, like the endpoint's other refusals, instead of
    /// ASP.NET's problem details, which have no message.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class ValidationMessageAttribute : ResultFilterAttribute
    {
        public override void OnResultExecuting(ResultExecutingContext context)
        {
            if (context.Result is not ObjectResult { Value: ValidationProblemDetails problem })
                return;

            // A "$" key means the JSON itself can't be read; its text is about parsing, not for people
            var message = problem.Errors.Keys.Any(k => k.StartsWith('$')) ? null : problem.Errors.Values.SelectMany(e => e).FirstOrDefault();
            context.Result = new BadRequestObjectResult(new ApiResponse<string>
            {
                Success = false,
                Message = string.IsNullOrEmpty(message) ? "Invalid request." : message
            });
        }
    }
}
