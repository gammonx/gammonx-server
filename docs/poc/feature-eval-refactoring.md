# Files
- BaseFeatureEvalServiceImpl.cs
- TwoPlaySearchEvaluator

While improving and experimenting with production inference I tested a lot of stuff and the implementation grew and has many switches. My aim is to remove all of the optional opt-in behavior and go with a default. We want to keep the current behavior.

## ParallelCandidateCount
We only want to go with the default value of `1`. Other branches can be removed

## BatchAcrossRolls
We only wan to go with the default value `true`. Other branches can be removed

## ReuseReplyBoard
We only wan to go with the default value `true`. Other branches can be removed¨

## ReuseFeatureBuffers
We only wan to go with the default value `true`. Other branches can be removed

## TwoPlaySearchEvaluator
has a normal/legacy implementation and a prepared one, we only want the prepared one

## Performance testing and metrics
also remove all related code in the performance harness, metrics stuff and diagnostics assembly. Also remove all related tests
