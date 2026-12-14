using Google.Apis.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;
using MomentBee.Api.Data.Entities;

namespace MomentBee.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(MomentBeeDbContext db, IConfiguration configuration) : ControllerBase
{
    public sealed record GoogleSignInRequest(string Credential);

    [HttpPost("google")]
    public async Task<IActionResult> GoogleSignIn(GoogleSignInRequest request, CancellationToken cancellationToken)
    {
        var clientId = configuration["Authentication:Google:ClientId"];
        if (string.IsNullOrWhiteSpace(clientId))
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Google sign-in is not configured.");
        if (string.IsNullOrWhiteSpace(request.Credential) || request.Credential.Length > 12_000)
            return BadRequest(new { error = "A valid Google credential is required." });

        GoogleJsonWebSignature.Payload payload;
        try
        {
            payload = await GoogleJsonWebSignature.ValidateAsync(request.Credential,
                new GoogleJsonWebSignature.ValidationSettings { Audience = [clientId] });
        }
        catch (InvalidJwtException)
        {
            return Unauthorized(new { error = "Google credential is invalid or expired." });
        }

        if (string.IsNullOrWhiteSpace(payload.Subject))
            return Unauthorized(new { error = "Google credential has no subject." });

        var identity = await db.ExternalIdentities.Include(x => x.Photographer)
            .SingleOrDefaultAsync(x => x.Provider == "google" && x.ProviderSubject == payload.Subject, cancellationToken);
        if (identity is null)
        {
            var photographer = new Photographer
            {
                DisplayName = string.IsNullOrWhiteSpace(payload.Name) ? "MomentBee Photographer" : payload.Name,
                Email = payload.Email
            };
            identity = new ExternalIdentity { Photographer = photographer, Provider = "google", ProviderSubject = payload.Subject };
            db.ExternalIdentities.Add(identity);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                identity = await db.ExternalIdentities.Include(x => x.Photographer)
                    .SingleOrDefaultAsync(x => x.Provider == "google" && x.ProviderSubject == payload.Subject, cancellationToken);
                if (identity is null) throw;
            }
        }

        return Ok(new { photographer = new { identity.Photographer.Id, identity.Photographer.DisplayName, identity.Photographer.Email } });
    }
}
