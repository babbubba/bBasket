using System.ComponentModel.DataAnnotations;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Security;

internal static class IdentityEndpoints
{
    public static void MapBasketIdentity(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Web authentication");
        auth.MapGet("/csrf", (IAntiforgery antiforgery, HttpContext context) =>
                TypedResults.Ok(new CsrfResponse(antiforgery.GetAndStoreTokens(context).RequestToken!)))
            .AllowAnonymous().WithName("getCsrf").WithSummary("Issue the current antiforgery request token.")
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        auth.MapPost("/session", SignInAsync)
            .AllowAnonymous().RequireRateLimiting(BasketIdentity.LoginRateLimit)
            .WithName("createWebSession").WithSummary("Create a web session for a provisioned account.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        auth.MapGet("/me", (RequestActor actor) => TypedResults.Ok(new SessionResponse(
                actor.UserId, actor.WorkspaceId, actor.Capabilities.Select(capability => capability.ToString()).ToArray())))
            .RequireAuthorization(BasketPolicies.Session)
            .WithName("getSession").WithSummary("Get the server-resolved web session.")
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        auth.MapDelete("/session", SignOutAsync)
            .RequireAuthorization()
            .WithName("deleteSession").WithSummary("Revoke the account's current web sessions.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> SignInAsync(LoginRequest request, UserManager<BasketUser> users,
        SignInManager<BasketUser> signIn)
    {
        if (!IsValidEmail(request.Email) || string.IsNullOrEmpty(request.Password) || request.Password.Length > 1024)
        {
            return TypedResults.BadRequest();
        }

        var user = await users.FindByEmailAsync(request.Email!.Trim());
        if (user is not { IsActive: true, TwoFactorEnabled: false })
        {
            return TypedResults.Unauthorized();
        }

        var result = await signIn.PasswordSignInAsync(user, request.Password, isPersistent: false, lockoutOnFailure: true);
        return result.Succeeded ? TypedResults.NoContent() : TypedResults.Unauthorized();
    }

    private static async Task<IResult> SignOutAsync(HttpContext context, RequestActor actor,
        UserManager<BasketUser> users, SignInManager<BasketUser> signIn, BasketDbContext db,
        CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(context.User);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var result = await users.UpdateSecurityStampAsync(user);
        if (!result.Succeeded && await db.Users.AsNoTracking().AnyAsync(
                current => current.Id == actor.UserId && current.IsActive &&
                           current.SecurityStamp == actor.SecurityStamp, cancellationToken))
        {
            return TypedResults.Conflict();
        }

        await signIn.SignOutAsync();
        return TypedResults.NoContent();
    }

    internal static bool IsValidEmail(string? email) => email?.Trim() is { Length: > 0 and <= 256 } value &&
        new EmailAddressAttribute().IsValid(value);
}

/// <summary>The antiforgery token to submit in the X-CSRF-TOKEN header.</summary>
internal sealed record CsrfResponse(string RequestToken);

/// <summary>Credentials for an existing bBasket account.</summary>
internal sealed record LoginRequest(string? Email, string? Password);

/// <summary>The authenticated account, workspace and capabilities resolved by the server.</summary>
internal sealed record SessionResponse(Guid ActorId, Guid? WorkspaceId, IReadOnlyList<string> Capabilities);
