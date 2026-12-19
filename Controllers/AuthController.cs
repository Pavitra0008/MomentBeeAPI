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

        return CreateSession(identity.Photographer);
    }

    [HttpPost("register")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("local-auth")]
    public async Task<IActionResult> Register(LocalRegisterRequest request, CancellationToken ct)
    {
        if (!CanIssueSession()) return Problem(statusCode: 503, title: "Session signing is not configured.");
        var userId = NormalizeUserId(request.UserId);
        var name = request.DisplayName?.Trim();
        if (userId is null || string.IsNullOrWhiteSpace(name) || name.Length > 160 || !ValidPassword(request.Password))
            return BadRequest(new { error = "Enter a name, a user ID of 3–32 letters, digits, dots, underscores or hyphens, and a password of 12–128 characters." });

        var credential = new LocalCredential
        {
            UserId = userId,
            Photographer = new Photographer { DisplayName = name }
        };
        credential.PasswordHash = PasswordHasher.HashPassword(credential, request.Password!);
        db.LocalCredentials.Add(credential);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        { return Conflict(new { error = "That user ID is already in use." }); }
        return CreateSession(credential.Photographer);
    }

    [HttpPost("login")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("local-auth")]
    public async Task<IActionResult> Login(LocalLoginRequest request, CancellationToken ct)
    {
        if (!CanIssueSession()) return Problem(statusCode: 503, title: "Session signing is not configured.");
        var userId = NormalizeUserId(request.UserId);
        if (userId is null || string.IsNullOrEmpty(request.Password) || request.Password.Length > 128)
            return Unauthorized(new { error = "Invalid user ID or password." });
        var credential = await db.LocalCredentials.Include(x => x.Photographer)
            .SingleOrDefaultAsync(x => x.UserId == userId, ct);
        var verification = PasswordHasher.VerifyHashedPassword(credential ?? DummyCredential.Value,
            credential?.PasswordHash ?? DummyCredential.Value.PasswordHash, request.Password);
        if (credential is null || verification == Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed)
            return Unauthorized(new { error = "Invalid user ID or password." });
        if (verification == Microsoft.AspNetCore.Identity.PasswordVerificationResult.SuccessRehashNeeded)
        {
            credential.PasswordHash = PasswordHasher.HashPassword(credential, request.Password);
            await db.SaveChangesAsync(ct);
        }
        return CreateSession(credential.Photographer);
    }

    public sealed record LocalRegisterRequest(string? DisplayName, string? UserId, string? Password);
    public sealed record LocalLoginRequest(string? UserId, string? Password);
    private static readonly Microsoft.AspNetCore.Identity.PasswordHasher<LocalCredential> PasswordHasher = new();
    private static readonly Lazy<LocalCredential> DummyCredential = new(() =>
    {
        var value = new LocalCredential();
        value.PasswordHash = PasswordHasher.HashPassword(value, Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        return value;
    });
    private static string? NormalizeUserId(string? value)
    {
        var trimmed = value?.Trim();
        return trimmed is not null && System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"\A[A-Za-z0-9._-]{3,32}\z")
            ? trimmed.ToUpperInvariant() : null;
    }
    private static bool ValidPassword(string? value) => value is { Length: >= 12 and <= 128 } && !string.IsNullOrWhiteSpace(value);
    private bool CanIssueSession() => Encoding.UTF8.GetByteCount(configuration["Authentication:Jwt:SigningKey"] ?? "") >= 32;

    private IActionResult CreateSession(Photographer photographer)
    {
        var signingKey = configuration["Authentication:Jwt:SigningKey"]!;
        var now = DateTime.UtcNow;
        var issuer = configuration["Authentication:Jwt:Issuer"] ?? "MomentBee.Api";
        var audience = configuration["Authentication:Jwt:Audience"] ?? "MomentBee.Web";
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, photographer.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, photographer.Email ?? string.Empty),
            new Claim("name", photographer.DisplayName),
            new Claim("role", "photographer")
        };
        var credentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(issuer, audience, claims, now, now.AddHours(1), credentials);
        return Ok(new
        {
            accessToken = new JwtSecurityTokenHandler().WriteToken(token),
            expiresAt = token.ValidTo,
            photographer = new { photographer.Id, photographer.DisplayName, photographer.Email }
        });
    }
}
