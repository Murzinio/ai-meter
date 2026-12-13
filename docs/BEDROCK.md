# Amazon Bedrock usage (aws-bedrock)

AI Meter reads your Amazon Bedrock usage through the **installed AWS CLI**, which signs every request with its
own credential chain (`~/.aws`, AWS SSO, environment variables). AI Meter never reads, copies or sends credentials,
and it starts the CLI without a shell. Reading usage requires AWS credentials with monitoring permissions.
AWS calls run in the background so the other cards keep updating while Bedrock refreshes.

## What is read

- **CloudWatch `GetMetricData`**, once per ~15 min (~30 min on battery), in the region chosen in Settings:
  six **dimensionless** queries, `Stat=Sum`, `Period=86400` (daily UTC buckets), month-to-date:
  - `AWS/Bedrock`: `Invocations`, `InputTokenCount`, `OutputTokenCount`
  - `AWS/BedrockMantle`: `Inferences`, `TotalInputTokens`, `TotalOutputTokens`

  One response gives today's and the month's totals per kind (six count rows). The two namespaces cover separate
  endpoint traffic (standard and Mantle), so their dimensionless aggregates are summed; dimensionless queries mean
  there are no per-model dimension variants to double-count. See
  [runtime metrics](https://docs.aws.amazon.com/bedrock/latest/userguide/monitoring-runtime-metrics.html) and
  [Mantle metrics](https://docs.aws.amazon.com/bedrock/latest/userguide/monitoring-mantle-metrics.html).
  The counts aggregate activity in the selected region. CloudWatch GetMetricData has AWS API charges, with six metrics requested per refresh.
- **CloudTrail `LookupEvents`** is used if CloudWatch denies access. It reads regional Event history for the
  current UTC month using the same profile. It counts successful Bedrock Runtime `Converse`, `ConverseStream`,
  `InvokeModel`, and `InvokeModelWithResponseStream` calls and joins stream completions to their requests for token counts.
  Counts are assigned to the UTC day the request started. If some events lack token counts, the app labels the
  known sum “reported”. If none have token counts for a window with requests, it shows “Unavailable”.
  Event delivery can lag. Coverage is limited to these Bedrock Runtime management events and excludes Mantle.
  If the lookup cannot finish within its time budget, the app keeps the previous reading. See
  [Bedrock Runtime events in CloudTrail](https://docs.aws.amazon.com/bedrock/latest/userguide/logging-using-cloudtrail.html).
- **Token estimate** (opt-in): change **Cost source** from **Off** to **Token estimate**, then select a source
  for the current UTC month under **Estimate from**.
  Both sources use published rates for Ergo 1.0 Global and US cross-Region inference profiles.
  [Amazon Ergo pricing](https://aws.amazon.com/products/ergo/pricing/)
  - **CloudTrail** uses reported input and output tokens from supported Bedrock Runtime events
    in the selected AWS region, regardless of client. It requires `cloudtrail:LookupEvents` and excludes
    cache charges and requests without token counts. The first lookup covers the month to date. Later lookups
    update the running total in memory using new events and a 15-minute overlap to catch delayed events. The total
    resets at the start of each UTC month and is rebuilt after an app restart.
  - **Local OpenCode history** includes reported cache reads and writes and covers this PC's OpenCode calls.
- **AWS billed spend** (opt-in): select **AWS Cost Explorer** in the **Cost source** dropdown to use `GetCostAndUsage`
  for the account-wide Bedrock spend of the current UTC
  month, `Filter` `SERVICE = 'Amazon Bedrock'` (does not include separately billed Marketplace services), `UnblendedCost`, `Granularity=MONTHLY`, through the **us-east-1** endpoint regardless of the
  selected CloudWatch region. The **AWS billed cost this month** row explains the account-wide scope in its tooltip.
  Each paginated query costs **$0.01** and the data
  can lag more than 24 hours, so it is refreshed **at most once per 24 hours** (the attempt time is persisted under
  `%APPDATA%\AIMeter` in UTC, scoped to the selected profile; failures keep the same spacing). The row is an estimate
  when AWS marks it so. Existing Cost Explorer opt-ins carry over to the dropdown, and the estimate source
  is disabled while AWS Cost Explorer is selected.

## IAM permissions

Minimal policy for the identity the AWS CLI uses:

```json
{
  "Version": "2012-10-17",
  "Statement": [
    { "Effect": "Allow", "Action": "cloudwatch:GetMetricData", "Resource": "*" },
    { "Effect": "Allow", "Action": "cloudtrail:LookupEvents", "Resource": "*" },
    { "Effect": "Allow", "Action": "ce:GetCostAndUsage", "Resource": "*" }
  ]
}
```

The usage card needs `cloudwatch:GetMetricData` or `cloudtrail:LookupEvents`. The **AWS Cost Explorer** option requires
`ce:GetCostAndUsage`. All three actions use `Resource: "*"`.

## Signing in with the AWS CLI

- `aws configure` (access key + secret), or
- `aws configure sso` then `aws sso login --profile <name>`, or
- environment variables (`AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY` / `AWS_SESSION_TOKEN`).

Choose a non-default profile in Settings → Services → Amazon Bedrock → *AWS CLI profile* (empty = the default
chain). Changing the profile or region drops the previous reading immediately, so no old account data is shown
under the new one.
