# Amazon Bedrock usage (aws-bedrock)

AI Meter reads your Amazon Bedrock usage through the **installed AWS CLI**, which signs every request with its
own credential chain (`~/.aws`, AWS SSO, environment variables). AI Meter never reads, copies or sends credentials,
and it starts the CLI without a shell. A Bedrock bearer-token inference key is **not** enough: the metrics below are CloudWatch/Cost Explorer permissions, not inference permissions.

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
  No `ListMetrics` call is made and no models are iterated. These are aggregate counts for the selected region, not per-model or per-key counters. CloudWatch GetMetricData also has AWS API charges; six metrics are requested per refresh.
- **Cost Explorer `GetCostAndUsage`** (opt-in, off by default): the account-wide Bedrock spend of the current UTC
  month, `Filter` `SERVICE = 'Amazon Bedrock'` (does not include separately billed Marketplace services), `UnblendedCost`, `Granularity=MONTHLY`, through the **us-east-1** endpoint regardless of the
  selected CloudWatch region, and always labelled *account-wide*. Each paginated query costs **$0.01** and the data
  can lag more than 24 hours, so it is refreshed **at most once per 24 hours** (the attempt time is persisted under
  `%APPDATA%\AIMeter`, scoped to the selected profile; failures keep the same spacing). The row is an estimate
  when AWS marks it so; it is removed when the toggle is off.

## IAM permissions

Minimal policy for the identity the AWS CLI uses:

```json
{
  "Version": "2012-10-17",
  "Statement": [
    { "Effect": "Allow", "Action": "cloudwatch:GetMetricData", "Resource": "*" },
    { "Effect": "Allow", "Action": "ce:GetCostAndUsage", "Resource": "*" }
  ]
}
```

`cloudwatch:GetMetricData` is required; `ce:GetCostAndUsage` only when the spend toggle is on (both need
`Resource: "*"` — CloudWatch metrics and Cost Explorer do not support resource-level permissions).

## Signing in with the AWS CLI

- `aws configure` (access key + secret), or
- `aws configure sso` then `aws sso login --profile <name>`, or
- environment variables (`AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY` / `AWS_SESSION_TOKEN`).

Choose a non-default profile in Settings → Services → Amazon Bedrock → *AWS CLI profile* (empty = the default
chain). Changing the profile or region drops the previous reading immediately, so no old account data is shown
under the new one.
