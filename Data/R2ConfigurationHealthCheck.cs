using Microsoft.Extensions.Diagnostics.HealthChecks;
using MomentBee.Api.Storage;

namespace MomentBee.Api.Data;

public sealed class R2ConfigurationHealthCheck(R2PhotoStorage storage) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(storage.IsConfigured
            ? HealthCheckResult.Healthy("R2 configuration is present.")
            : HealthCheckResult.Unhealthy("R2 configuration is missing."));
}
