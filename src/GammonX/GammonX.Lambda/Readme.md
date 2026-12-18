# Lambda Function Container

## Function and their Payloads
- See [Lambda Functions](LambdaFunctions.cs)
- See [Lambda Function Payloads](../GammonX.Lambda.Tests/Data/)

## Configuration
- `AWS__CACHE_TYPE` selects `LOCAL` (default) or `DISTRIBUTED` and must match
  the game service's `GAME_SERVICE__CACHE_TYPE`.
  - `LOCAL` ignores `AWS__DYNAMODB_CACHE_TABLENAME` and does not register the
    `/lobby/{operation}`, `/session/{operation}` and `/analysis/{operation}`
    routes; they return HTTP 404.
  - `DISTRIBUTED` requires `AWS__DYNAMODB_CACHE_TABLENAME` and serves the cache
    API below. Startup fails without the table name.
- Tables are only created on cold start against a local DynamoDB endpoint
  (empty `AWS__REGION`, e.g. DynamoDB Local or LocalStack). With a region set,
  the Lambda neither describes nor creates tables; the infrastructure
  provisions them, including TTL on `Ttl` for the cache table. See the
  [storage](../../../docs/dynamodb-storage-table.md) and
  [cache](../../../docs/dynamodb-cache-table.md) table schemas.

## Cache API requests
- `/lobby/{operation}`, `/session/{operation}` and `/analysis/{operation}`
  (the [match analysis](../../../docs/match-analysis.md#analysis-api-game-server)
  cache) share request handling in
  [CacheRequest.cs](Handlers/api/cache/CacheRequest.cs).
- A body that cannot be read as the command returns HTTP 400, which the game
  server does not retry.
- Storage work is canceled one second before the invocation's remaining time
  runs out. The request then returns a retryable HTTP 503 instead of being cut
  off without a response.

## How to
- set env variable `AWS_LAMBDA_FUNCTION_NAME` in [`docker-compose.yml`](../../../docker-compose.yml)
- run `docker compose build lambda-service`
- OR run `docker compose up lambda-service`
- run `curl -XPOST "http://localhost:900{x}/2015-03-31/functions/function/invocations" -d '{PAYLOAD}'`