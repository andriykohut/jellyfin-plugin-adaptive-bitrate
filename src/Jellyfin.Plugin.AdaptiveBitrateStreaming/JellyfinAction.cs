using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>Runs the Jellyfin action behind a request once more, with some of its arguments changed.</summary>
public static class JellyfinAction
{
    /// <summary>Runs the action. The answer to the request itself isn't affected.</summary>
    /// <param name="context">The request.</param>
    /// <param name="changes">The arguments to change, by name. Names are compared without regard to case.</param>
    /// <returns>What the action returned.</returns>
    public static Task<ActionResult> Run(ActionExecutingContext context, IReadOnlyDictionary<string, object?> changes)
    {
        var method = ((ControllerActionDescriptor)context.ActionDescriptor).MethodInfo;
        var arguments = method.GetParameters().Select(p =>
            changes.TryGetValue(p.Name!, out var changed) ? changed
            : context.ActionArguments.TryGetValue(p.Name!, out var sent) ? sent
            : p.HasDefaultValue ? p.DefaultValue : null).ToArray();
        return (Task<ActionResult>)method.Invoke(context.Controller, arguments)!;
    }
}
