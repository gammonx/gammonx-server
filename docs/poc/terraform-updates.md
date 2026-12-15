# Terraform Updates

## Game Service
- sqs policy allow GetQueueAttributesAsync for game service ecs container
- additional env variables
    - WORK_QUEUE__PLAYER_CREATED_QUEUE_URL
    - AWS__DYNAMODB_CACHE_TABLENAME
    - GAME_SERVICE__CACHE_TYPE (LOCAL|DISTRIBUTED) 
    - REPOSITORY__REGION
        - enables SigV4 signing of the cache requests; required outside Development
        - required for DISTRIBUTED cache type
    - GAME_SERVICE__CACHE_TIMEOUT_SECONDS (default 5), 
    - GAME_SERVICE__CACHE_MAX_RETRY_ATTEMPTS (default 3), 
    - GAME_SERVICE__CACHE_RETRY_BASE_DELAY_MILLISECONDS (default 100)
    - GAME_SERVICE__WORKER_IDLE_TIMEOUT_SECONDS=600
    - BOT_SERVICE__TIMEOUT_SECONDS=5
    - BOT_SERVICE__MAX_RETRY_ATTEMPTS=1
    - BOT_SERVICE__RETRY_BASE_DELAY_MILLISECONDS=1000

## DynamoDb Table
- used for AWS__DYNAMODB_CACHE_TABLENAME
    - enable TTL on attribute `Ttl`

## Lambda/API Gateway
- additional env variables (only when switching to DISTRIBUTED)
    - AWS__CACHE_TYPE=DISTRIBUTED (default LOCAL)
    - AWS__DYNAMODB_CACHE_TABLENAME
- api gateway: `POST /lobby/{operation}` and `POST /session/{operation}` with authorization `AWS_IAM`
- game service task role policy allow `execute-api:Invoke` on `arn:aws:execute-api:{region}:{account}:{api-id}/{stage}/POST/lobby/*` and `.../POST/session/*`
- AWS__CACHE_TYPE (LOCAL|DISTRIBUTED) 

## General
- LOG_LEVEL__DEFAULT=Warn
- LOG_LEVEL__MICROSOFTASPNETCORE=Warn

## Mars Service
- container image changed to `Linux/ARM64` (onnx supports it) > task update

# New (12.12.2026)

## Mars Service
- optional env variables of the analysis endpoint (defaults in code)
    - ANALYSIS__MAX_CONCURRENT_GAMES=1
    - ANALYSIS__MAX_DEGREE_OF_PARALLELISM=2
    - ANALYSIS__SEARCH_DEPTH=OnePly
    - ANALYSIS__QUEUE_TIMEOUT_SECONDS=30
    - ANALYSIS__TOP_CANDIDATE_COUNT=5

## Lambda/API Gateway
- api gateway: `GET /players/{id}/matches` (match listing, read by the app client) routed to the storage lambda, with the same authorization as `GET /players/{id}/games`
- api gateway: `GET /matches/{id}/history` (stored match history, read by the game service only) routed to the storage lambda, with authorization `AWS_IAM`
- game service task role policy allow `execute-api:Invoke` on `.../GET/matches/*/history`
- api gateway: `POST /analysis/{operation}` (`get`, `put`, `claim`, `release` for the DISTRIBUTED analysis cache) routed to the cache lambda, with authorization `AWS_IAM`
- game service task role policy allow `execute-api:Invoke` on `.../POST/analysis/*`

## Game Service
- optional env variable (default in code)
    - BOT_SERVICE__ANALYSIS_TIMEOUT_SECONDS=120
- REPOSITORY__REGION is now required wherever the storage API is used: it also signs the storage requests, because `GET /matches/{id}/history` is authorized with `AWS_IAM`
- additional sqs queue env variable `WORK_QUEUE__ANALYSIS_COMPLETED_QUEUE_URL`

## SQS
- additional queue `ANALYSIS_COMPLETED_QUEUE`
- event source mapping for `ReportBatchItemFailures`
