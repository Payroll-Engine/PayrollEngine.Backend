using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Filters;

namespace PayrollEngine.Api.Core;

/// <summary>Read or write semantic of an API action</summary>
public static class ActionSemantic
{
    /// <summary>Test for an action without changes: GET, HEAD and POST marked with <see cref="ReadSemanticAttribute"/></summary>
    /// <param name="context">The action context</param>
    /// <returns>True for a reading action</returns>
    public static bool IsRead(ActionExecutingContext context)
    {
        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method))
        {
            return true;
        }
        return HttpMethods.IsPost(method) &&
               context.ActionDescriptor.EndpointMetadata.OfType<ReadSemanticAttribute>().Any();
    }
}
