using Google.Apis.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MomentBee.Api.Data;
using MomentBee.Api.Data.Entities;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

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
        var signingKey = configuration["Authentication:Jwt:SigningKey"];
        if (string.IsNullOrWhiteSpace(clientId))
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Google sign-in is not configured.");
        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "MomentBee session signing is not configured with a 32-byte key.");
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
        if (!payload.EmailVerified)
            return Unauthorized(new { error = "Google email is not verified." });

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

        var now = DateTime.UtcNow;
        var issuer = configuration["Authentication:Jwt:Issuer"] ?? "MomentBee.Api";
        var audience = configuration["Authentication:Jwt:Audience"] ?? "MomentBee.Web";
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, identity.Photographer.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, identity.Photographer.Email ?? string.Empty),
            new Claim("name", identity.Photographer.DisplayName),
            new Claim("role", "photographer")
        };
        var credentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(issuer, audience, claims, now, now.AddHours(1), credentials);
        return Ok(new
        {
            accessToken = new JwtSecurityTokenHandler().WriteToken(token),
            expiresAt = token.ValidTo,
            photographer = new { identity.Photographer.Id, identity.Photographer.DisplayName, identity.Photographer.Email }
        });
    }
}
