# Razorpay setup

MomentBee sells one-time, 12-month plan access. Prices in `Payments/RazorpayService.cs` are in paise and must match the pricing page. Existing active access is preserved and a purchased plan starts after any already scheduled paid access.

## Configure test mode

1. Create Razorpay test API keys in the Razorpay dashboard.
2. Set these variables in Render's Environment settings:
   - `Payments__Razorpay__KeyId` — test key ID
   - `Payments__Razorpay__KeySecret` — test key secret
   - `Payments__Razorpay__WebhookSecret` — a separate, strong secret you choose
3. In Razorpay Webhooks, add `https://momentbee-api.onrender.com/api/payments/razorpay/webhook`, enter the same webhook secret, and select `payment.captured`.
4. Enable automatic payment capture in Razorpay. Only captured payments activate a plan.
5. Apply the EF migration to Neon before deploying the new API. From `C:\\MomentLink\\Backend\\MomentBee.Api`, set `ConnectionStrings__MomentBee` to the intended Neon connection string in the current PowerShell session, then run:

   ```powershell
   dotnet tool restore
   dotnet tool run dotnet-ef database update
   ```

   Check the target database before running the update. Do not commit credentials.
6. Deploy the backend and frontend, then test a successful payment, cancellation and failed payment using Razorpay test mode. Confirm the account plan appears and webhook deliveries succeed.

## Launch

Complete Razorpay account activation and replace test keys and webhook configuration with live credentials. Confirm prices, applicable tax treatment and refund policies before accepting real payments. The contact fields prefill Razorpay checkout; GST invoice generation, refunds and automatic renewals are not implemented.

The server verifies checkout signatures and checks the payment's captured status, order, amount and currency with Razorpay. Signed webhooks provide a second path to fulfilment. Duplicate notifications do not grant additional access.
