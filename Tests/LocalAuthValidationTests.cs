using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using MomentBee.Api.Controllers;
using Xunit;

namespace MomentBee.Tests;

public sealed class LocalAuthValidationTests
{
    private static AuthController Controller(bool signingConfigured = true)
    {
        var settings = new Dictionary<string, string?>();
        if (signingConfigured) settings["Authentication:Jwt:SigningKey"] = new string('x', 32);
        return new AuthController(null!, new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
    }

    [Theory]
    [InlineData("ab", "long-password-123")]
    [InlineData("bad id", "long-password-123")]
    [InlineData("valid-id", "short")]
    [InlineData("valid-id", "            ")]
    public async Task RegistrationRejectsInvalidCredentialsBeforeDatabaseAccess(string userId, string password)
    {
        var result = await Controller().Register(new("Photographer", userId, password), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task RegistrationRejectsMissingSigningKey()
    {
        var result = await Controller(false).Register(new("Photographer", "valid-id", "long-password-123"), CancellationToken.None);
        Assert.Equal(503, Assert.IsType<ObjectResult>(result).StatusCode);
    }

    [Fact]
    public async Task LoginRejectsInvalidUserIdBeforeDatabaseAccess()
    {
        var result = await Controller().Login(new("invalid id", "long-password-123"), CancellationToken.None);
        Assert.IsType<UnauthorizedObjectResult>(result);
    }
}
