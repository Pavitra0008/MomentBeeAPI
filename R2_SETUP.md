# Cloudflare R2 setup for MomentBee

The API uses R2's S3-compatible endpoint. Create a **Standard** bucket, then create an R2 API token with read/write access limited to that bucket. Store the Access Key ID and Secret Access Key as secrets; do not put them in source control or send them in chat.

Set these environment variables for the API process:

```powershell
$env:Storage__R2__AccountId = "98c164678e6af081c6e9cefd0a570dba"
$env:Storage__R2__Bucket = "momentbee"
$env:Storage__R2__AccessKeyId = "1a6cb2d8f9b6d9e4f83c464a598dee6e"
$env:Storage__R2__SecretAccessKey = "2f8a9ee5901800e9c13a9d32fca839b3acd53a7e1178c537b5d890471bd021ab"
```

The account ID is shown in Cloudflare's account overview. Create the R2 token from **R2 > Manage R2 API Tokens**. Set the variables in the environment used to run the API; for deployed services, use that host's secret/environment-variable settings.

## Bucket CORS

In the bucket's **Settings > CORS policy**, allow the web app origins and direct browser transfer methods. Example policy (replace or remove origins to match your deployments):

```json
[
  {
    "AllowedOrigins": [
      "http://localhost:4200",
      "https://momentbee.pavitrakadam141.workers.dev"
    ],
    "AllowedMethods": ["GET", "PUT", "HEAD"],
    "AllowedHeaders": ["Content-Type"],
    "ExposeHeaders": ["ETag"],
    "MaxAgeSeconds": 3600
  }
]
```

The frontend asks the API for a 10-minute, single-object upload URL, uploads directly to R2, then calls the completion endpoint. Guest gallery image links are signed and expire after 15 minutes. Do not enable public bucket access.

## Free allowance

R2's Standard class includes 10 GB-month storage, 1 million Class A requests, 10 million Class B requests, and free egress per billing month. This integration does not impose a 10 GB hard cap: R2 bills usage above the free allowance. Monitor usage and configure Cloudflare billing alerts. Cloudflare's free allowance is a monthly billing allowance, not an account-wide permanent storage ceiling.
