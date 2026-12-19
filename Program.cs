using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using MomentBee.Api.Data;
using MomentBee.Api.Storage;
using MomentBee.Api.Payments;
using System.Text;
using System.Diagnostics;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
// Keep secrets supplied by the process environment authoritative over local JSON settings.
builder.Configuration.AddEnvironmentVariables();

// Add services to the container.

builder.Services.AddControllers();
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("local-auth", context => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
        {
            PermitLimit = 15, Window = TimeSpan.FromMinutes(1), QueueLimit = 0,
            AutoReplenishment = true
        }));
});
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
var connectionString = builder.Configuration.GetConnectionString("MomentBee")
    ?? throw new InvalidOperationException("Connection string 'MomentBee' is not configured.");
builder.Services.AddDbContext<MomentBeeDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddDataProtection();
builder.Services.AddSingleton<R2PhotoStorage>();
builder.Services.AddSingleton<DownloadFileTickets>();
builder.Services.AddHttpClient<RazorpayService>(client =>
{
    client.BaseAddress = new Uri("https://api.razorpay.com/v1/");
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddHostedService<DownloadArchiveWorker>();
builder.Services.AddSingleton<GuestWatermarkService>();
builder.Services.AddHostedService<PhotoProcessingWorker>();
builder.Services.AddHostedService<EventPhotoCleanupWorker>();
builder.Services.AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"])
    .AddCheck<R2ConfigurationHealthCheck>("r2-configuration", tags: ["ready"]);
builder.Services.AddCors(options => options.AddPolicy("MomentBeeFrontend", policy => policy
    .WithOrigins("http://localhost:4200", "https://momentbee.pavitrakadam141.workers.dev")
    .AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("X-Correlation-ID")));
var jwtIssuer = builder.Configuration["Authentication:Jwt:Issuer"] ?? "MomentBee.Api";
var jwtAudience = builder.Configuration["Authentication:Jwt:Audience"] ?? "MomentBee.Web";
var jwtKey = builder.Configuration["Authentication:Jwt:SigningKey"];
if (!string.IsNullOrWhiteSpace(jwtKey))
{
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuer = jwtIssuer,
            ValidateAudience = true, ValidAudience = jwtAudience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(60)
        };
    });
}

var app = builder.Build();
var r2Storage = app.Services.GetRequiredService<R2PhotoStorage>();
app.Logger.LogInformation("R2 settings loaded: {Configured}; missing settings: {MissingSettings}",
    r2Storage.IsConfigured, string.Join(", ", r2Storage.MissingSettings));

var requestLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("RequestTrace");
app.Use(async (context, next) =>
{
    var suppliedId = context.Request.Headers["X-Correlation-ID"].FirstOrDefault();
    var correlationId = !string.IsNullOrWhiteSpace(suppliedId)
        && Regex.IsMatch(suppliedId, "^[A-Za-z0-9-]{8,64}$", RegexOptions.CultureInvariant)
            ? suppliedId
            : Guid.NewGuid().ToString("N");
    context.TraceIdentifier = correlationId;
    context.Response.OnStarting(() =>
    {
        context.Response.Headers["X-Correlation-ID"] = correlationId;
        return Task.CompletedTask;
    });

    var path = context.Request.Path.Value ?? "/";
    if (path.StartsWith("/api/gallery/", StringComparison.OrdinalIgnoreCase))
        path = "/api/gallery/[redacted]";

    using var scope = requestLogger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });
    var timer = Stopwatch.StartNew();
    requestLogger.LogInformation("HTTP {Method} {Path} started", context.Request.Method, path);
    try
    {
        await next(context);
    }
    catch (Exception exception)
    {
        if (!context.Response.HasStarted) context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        requestLogger.LogError(exception, "Unhandled exception while processing {Method} {Path}", context.Request.Method, path);
        throw;
    }
    finally
    {
        timer.Stop();
        if (timer.ElapsedMilliseconds >= 1500 || context.Response.StatusCode >= 500)
            requestLogger.LogWarning("HTTP {Method} {Path} returned {StatusCode} after {ElapsedMs} ms",
                context.Request.Method, path, context.Response.StatusCode, timer.ElapsedMilliseconds);
        requestLogger.LogInformation("HTTP {Method} {Path} completed with {StatusCode} in {ElapsedMs} ms",
            context.Request.Method, path, context.Response.StatusCode, timer.ElapsedMilliseconds);
    }
});

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.UseCors("MomentBeeFrontend");
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();

// Liveness should report that the API process is running, regardless of dependencies.
app.MapHealthChecks("/health", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => !check.Tags.Contains("ready")
});
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
});

app.UseAuthorization();

app.MapControllers();

app.Run();
