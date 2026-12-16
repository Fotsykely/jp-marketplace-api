using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;

namespace JP.Api.Controllers;

/// <summary>Helpers shared by the controllers that work with the logged-in user.</summary>
public abstract class ApiControllerBase : ControllerBase
{
    // Id of the logged-in user ("sub" claim), null if missing or malformed
    protected Guid? CurrentUserId =>
        Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id) ? id : null;

    /// <summary>
    /// 409 for an action that needs a confirmed e-mail address. The "code" lets the front end tell this refusal
    /// apart and send the person to the page where they can ask for a new confirmation mail.
    /// </summary>
    protected ActionResult EmailNotConfirmed()
    {
        var problem = new ProblemDetails
        {
            Title = "Confirmez votre adresse e-mail pour continuer : un lien vous a été envoyé à l'inscription."
        };
        problem.Extensions["code"] = "email_not_confirmed";
        return Conflict(problem);
    }

    protected ActionResult InvalidField(string field, string message)
    {
        ModelState.AddModelError(field, message);
        return ValidationProblem(ModelState);
    }
}
