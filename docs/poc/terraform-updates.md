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
- contaimer image changed to `Linux/ARM64` (onnx supports it) > task update