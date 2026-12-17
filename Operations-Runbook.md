# MomentBee operations

## Checks and alerts

- /health reports process liveness. /health/ready checks PostgreSQL connectivity and whether R2 settings are present. The readiness check does not contact R2 or prove that credentials work.
- Configure an external uptime monitor for the deployed /health/ready URL and route alerts to the operator. Monitor /health separately to distinguish process failures from dependency failures.
- RequestTrace logs a warning for HTTP 5xx and requests taking at least 1.5 seconds. Correlate reports with X-Correlation-ID. Gallery paths are redacted in these application logs. Review hosting-provider access logs separately for token exposure.
- Alert on repeated 5xx, processing failures, queue growth and missing readiness. Photo processing logs include duration and byte sizes. Verify alert delivery with a controlled staging failure.
- Run a real staging upload and guest download to verify R2 permissions and browser CORS. Keep buckets private.

## Local verification

From the API directory in PowerShell 7, with Docker running:

    dotnet test .\Tests\MomentBee.Tests.csproj
    .\Tests\LoadTest.ps1 -Requests 200 -Concurrency 20

The load script starts a disposable local PostgreSQL container and API, seeds 125 photos, verifies a dump/restore and runs HTTP gallery metadata requests. It stops its own container and API afterward. It uses fake R2 credentials and does not transfer images. Increase the request count and concurrency within the script limits as needed.

For the synthetic image encoding benchmark:

    $env:MOMENTBEE_IMAGE_BENCHMARK = '1'
    dotnet test .\Tests\MomentBee.Tests.csproj --filter FullyQualifiedName~ImageProcessingBenchmark --logger "console;verbosity=detailed"
    Remove-Item Env:\MOMENTBEE_IMAGE_BENCHMARK

This benchmark measures local display and thumbnail encoding for 12 synthetic images. Measure a real staging bulk upload separately, including R2 transfer, processing queue age and memory use.

## Production recovery rehearsal

1. Check the Neon project's configured history window and available restore options.
2. Create an isolated branch from a known recovery point. Keep production untouched.
3. Connect a staging API to that branch using a separate environment configuration.
4. Verify event, photo and access-link counts and sample gallery access. Confirm the matching R2 objects exist.
5. Record the recovery time and results. Remove the temporary branch after review.

Database recovery does not restore deleted R2 objects. Define a separate object backup and retention policy consistent with privacy requirements.

## Private image delivery

Presigned R2 URLs are temporary bearer credentials and do not work on R2 custom domains. The current derivatives use private browser caching. A shared CDN design needs an authorization layer and a private cache strategy with revocation tests. Do not make the existing bucket public to enable caching.

## Policy review

The public policy pages remain drafts. Before launch, confirm the legal entity and contact details, jurisdictions, retention and deletion periods, processor list, guest access rules, and the actual support and cancellation procedures. Have the final text reviewed and publish its effective date.
