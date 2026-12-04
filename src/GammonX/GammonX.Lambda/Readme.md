# Lambda Function Container

## Function and their Payloads
- See [Lambda Functions](LambdaFunctions.cs)
- See [Lambda Function Payloads](../GammonX.Lambda.Tests/Data/)

## Cache API requests
- `/lobby/{operation}` and `/session/{operation}` share request handling in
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