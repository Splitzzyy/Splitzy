using Microsoft.AspNetCore.Mvc.Filters;

namespace splitzy_dotnet.Extensions
{
    /// <summary>
    /// Answers no sooner than this, so the response time doesn't tell which of its paths the action took, e.g. whether
    /// an email has an account. The action's own time counts; one that takes longer is not slowed down.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class MinimumDurationAttribute(int milliseconds) : Attribute, IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var minimum = Task.Delay(milliseconds, context.HttpContext.RequestAborted);
            await next();
            await minimum.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); // canceled: nobody waits for the answer
        }
    }
}
