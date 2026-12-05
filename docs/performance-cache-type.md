# Cache type performance baseline

This baseline compares the cost of the match session repository with
`GAME_SERVICE__CACHE_TYPE=LOCAL` against `DISTRIBUTED`. It uses the repository
stages of the [game-server performance harness](../src/GammonX/GammonX.Server.Performance/README.md#cache-type).
The harness options, stages and measurement rules are documented in that README.

## Summary

- On a local LocalStack stack, every repository operation is at least three
  orders of magnitude slower with `DISTRIBUTED`. A complete Backgammon turn
  takes 1.1 to 1.7 s instead of 0.5 to 1.1 ms. A single game-state query takes
  64 to 151 ms instead of under 0.25 ms.
- The cost is dominated by gateway round trips, not by CPU in the game server.
  The distributed run used 0.04 CPU cores on average. Each lease reads the
  session snapshot and its history page; each commit writes the history head
  page and the snapshot. That adds up to roughly 20 requests per turn. The
  observed times imply about 40 to 70 ms per round trip through LocalStack API
  Gateway, the Lambda container and DynamoDB Local. This per-request figure is
  derived from the request pattern, not measured directly.
- The per-match lease is held while those requests run. The summed lease hold
  time per turn grows from under 1.2 ms to 0.6 to 1.2 s. Commands for the same
  match on one game server queue behind each other for that time.
- Allocations per turn grow 1.7 to 2.7 times on the opening and spread
  fixtures (HTTP, JSON and SigV4 overhead, plus snapshot serialization). A lease
  load costs about 40 KB even when the response is small (`waiting-query`).
- History size matters for allocation: with 1,000 history events a turn
  allocates 4.3 MB instead of 0.49 MB, and one query allocates 0.56 to 0.59 MB
  instead of 1.4 to 34 KB. A history page holds up to 1,024 events, and the
  head page of the running game is rewritten on every commit and re-read on
  every lease. Latency did not grow measurably in this setup.
- SignalR message sizes, legal-sequence counts and full move generations are
  identical in both modes. The cache type does not change what is sent to
  clients.

These numbers describe a local development stack. They are not AWS latency
and must not be read as production response times; see
[Caveats](#caveats).

## Environment

| Property | Value |
|---|---|
| Recorded | 2026-12-05, LOCAL 11:22 UTC, DISTRIBUTED 11:28 UTC, LOCAL repeat 11:28 UTC |
| Revision | `c8448fe` plus uncommitted working-tree changes (server module `dc2b0430-6281-4a8c-8c0b-f2b9479bfb18`, identical in all runs) |
| Host | Intel Core Ultra 7 265H, 16 logical processors, 31 GB RAM, Windows 11 (10.0.26300) |
| Harness | .NET 10.0.14, X64, Release, workstation GC, tiered compilation off |
| Containers | Docker 29.9.3 (linux/amd64, 16 CPUs, 15.35 GB): `localstack/localstack:4.4.0` (API Gateway and Lambda, Debug Lambda zip from `scripts/lambda-zip.sh`), `amazon/dynamodb-local` with `-sharedDb` |
| Background | The compose `game-service` (DISTRIBUTED, parked workers), `mars-service` and `wildbg-service` containers were running idle; total container CPU was about 2 % before the run |
| Limits | `--cpu-limit unconstrained-local --memory-limit-mb unconstrained-local` |
| Samples | 30 measured, 5 warmup, `--telemetry off` |

## Commands

From the repository root, with the stack started by
`docker compose up -d aws-stack-local dynamodb-local`:

```powershell
dotnet build src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj -c Release
dotnet run --project src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj -c Release --no-build -- --cache-type local --iterations 30 --warmup 5 --telemetry off --cpu-limit unconstrained-local --memory-limit-mb unconstrained-local --output out/performance/cache-local.json
dotnet run --project src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj -c Release --no-build -- --cache-type distributed --iterations 30 --warmup 5 --telemetry off --cpu-limit unconstrained-local --memory-limit-mb unconstrained-local --compare out/performance/cache-local.json --output out/performance/cache-distributed.json
dotnet run --project src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj -c Release --no-build -- --cache-type local --iterations 30 --warmup 5 --telemetry off --cpu-limit unconstrained-local --memory-limit-mb unconstrained-local --compare out/performance/cache-local.json --output out/performance/cache-local-repeat.json
```

The raw results and `*.comparison.json` files are written to the git-ignored
`out/performance/` directory.

## Repository stages

Times are milliseconds per operation; `B/op` is the mean allocation per
operation. Lease ms is the summed repository lease hold time in one untimed
replay. LOCAL counts current-thread allocations; DISTRIBUTED counts
process-wide allocations (see [Caveats](#caveats)).

| Fixture | Stage | LOCAL mean / p95 ms | DISTRIBUTED mean / p95 ms | Δ mean | LOCAL B/op | DISTRIBUTED B/op | LOCAL lease ms | DISTRIBUTED lease ms |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| `Backgammon-opening-12` | `repository-turn` | 0.531 / 1.067 | 1101.6 / 1787.0 | +1101.1 ms | 260,773 | 696,494 | 0.430 | 580.0 |
| `Backgammon-opening-12` | `active-query` | 0.020 / 0.022 | 100.2 / 134.3 | +100.2 ms | 34,488 | 74,441 | 0.022 | 0.2 |
| `Backgammon-opening-12` | `waiting-query` | 0.001 / 0.001 | 150.6 / 310.6 | +150.6 ms | 1,432 | 41,911 | 0.000 | 0.1 |
| `Backgammon-opening-11` | `repository-turn` | 0.535 / 1.263 | 1611.0 / 2711.4 | +1610.4 ms | 362,426 | 922,689 | 0.417 | 1080.0 |
| `Backgammon-opening-11` | `active-query` | 0.040 / 0.057 | 119.8 / 168.8 | +119.8 ms | 49,064 | 89,392 | 0.032 | 0.2 |
| `Backgammon-opening-11` | `waiting-query` | 0.002 / 0.002 | 85.8 / 157.7 | +85.8 ms | 1,496 | 41,834 | 0.002 | 0.1 |
| `Backgammon-spread-11` | `repository-turn` | 1.051 / 2.344 | 1748.3 / 2894.6 | +1747.2 ms | 789,217 | 1,345,808 | 0.732 | 1217.4 |
| `Backgammon-spread-11` | `active-query` | 0.228 / 0.341 | 87.8 / 129.9 | +87.6 ms | 260,000 | 300,640 | 0.203 | 0.8 |
| `Backgammon-spread-11` | `waiting-query` | 0.000 / 0.001 | 97.4 / 154.1 | +97.4 ms | 1,496 | 41,853 | 0.000 | 0.1 |
| `Backgammon-history1000-12` | `repository-turn` | 1.091 / 4.144 | 1665.5 / 2986.1 | +1664.4 ms | 485,618 | 4,270,610 | 1.139 | 918.5 |
| `Backgammon-history1000-12` | `active-query` | 0.042 / 0.127 | 63.7 / 79.5 | +63.6 ms | 34,488 | 588,086 | 0.051 | 0.2 |
| `Backgammon-history1000-12` | `waiting-query` | 0.001 / 0.002 | 84.9 / 172.6 | +84.9 ms | 1,432 | 555,028 | 0.001 | 0.1 |

The query lease hold time stays small in DISTRIBUTED because the lease is
created after the snapshot has been loaded. The load itself happens while the
per-match gate is held, so it still blocks other commands for that match.

DISTRIBUTED p95 is 1.25 to 2.1 times its mean, so the distributed timings
vary a lot. The `waiting-query` and `active-query` differences between
fixtures are within that spread. The query response size differs, but the
request pattern is the same.

## Control stages and noise

The other stages do not touch the repository. The table shows their median
change across all 12 fixtures relative to the first LOCAL run.

| Control stage | Fixtures | DISTRIBUTED run | LOCAL repeat run |
|---|---:|---:|---:|
| `clone` | 12 | -22.0 % | -21.2 % |
| `generate` | 12 | -22.7 % | -25.1 % |
| `move-command` | 12 | -31.2 % | -25.0 % |
| `payload` | 12 | -31.2 % | -16.6 % |
| `project-generated` | 12 | -26.0 % | -29.1 % |
| `serialize` | 12 | -31.3 % | -31.9 % |

The first LOCAL run was about 20 to 30 % slower on every unaffected stage than
both later runs, which agree with each other. This points to a machine or CPU
power-state effect during the first run, not a cache-type effect. The LOCAL
repository stages also varied by up to ±50 % between the two LOCAL runs,
because their sub-millisecond samples are short. Both effects are negligible
against the DISTRIBUTED differences. Allocations of the LOCAL repository
stages were identical between the two LOCAL runs, except
`Backgammon-history1000-12` `repository-turn` (485,618 versus 481,666 B/op).

## Process totals

| Run | Elapsed s | CPU s | Avg cores | Allocated MB | GC pause ms | First-chance exceptions |
|---|---:|---:|---:|---:|---:|---:|
| LOCAL | 6.8 | 6.6 | 0.98 | 2,089 | 2,338 | 0 |
| DISTRIBUTED | 345.8 | 14.5 | 0.04 | 2,336 | 2,407 | 3 |
| LOCAL repeat | 6.1 | 6.2 | 1.01 | 2,070 | 2,165 | 0 |

These totals include fixture preparation and warmup. In DISTRIBUTED mode
preparation includes lobby `join`/`pair` and match creation over the gateway.
The run completed, so the three first-chance exceptions were handled; the
harness does not record their source or stage. If they came from cache client
retries, they may have inflated individual distributed samples.

## Caveats

- **Not AWS latency.** LocalStack API Gateway, a Debug Lambda build in a local
  container and DynamoDB Local on Docker Desktop for Windows replace API
  Gateway, Lambda and DynamoDB. Expect different absolute round-trip times in
  AWS; the number of round trips per command does not change.
- **Single client, no contention.** One process issues one request at a time.
  Throughput, concurrent matches, cold starts and conditional-write conflicts
  between game servers are not measured.
- **Allocation scope differs.** DISTRIBUTED counts process-wide allocations,
  because HTTP continuations run on thread-pool threads. This includes small
  background allocations of the harness and HTTP stack. LOCAL counts
  current-thread allocations only.
- **Component benchmark.** No SignalR host, transport, timers, authentication,
  bot inference or SQS are involved. Lobby setup, match creation and cleanup
  are outside the measured samples.
- **History pages.** Every fixture is the first game of a match, and the
  1,000-event fixture stays within one history page (up to 1,024 events). Each
  further page, whether from a longer game or from an earlier game of the same
  match, adds one sequential `read-history` request to every lease load. It also
  adds one page lookup inside every `commit`. Pages that a lease already read
  are not written again on commit.

## Potential improvements

> Future work. None of these changes are implemented. The latency effects
> below are estimates derived from the request pattern, not measurements.

### Current request pattern

Each player command (roll, move or end turn) acquires one lease and commits
once. With `DISTRIBUTED` that costs four sequential gateway requests:

| Step | Request | Work in the Lambda |
|---|---|---|
| Lease load | `read` | Head and revision snapshot reads |
| Lease load | `read-history` | One request per history page, per game |
| Commit | `write-history` | Head (or lobby) and successor page checks, then a page write |
| Commit | `commit` | Receipt, head, previous revision, lobby and page checks, then one transaction |

A turn (roll > move > move > end turn) therefore makes about 16 requests, and
about 24 with doubles. The benchmark turn makes 19 and 25 because it adds a
check-only lease and a final removal.

Estimated for AWS, warm, in one region: about 100–160 ms per command and
0.4–0.95 s of summed server time per turn. That is acceptable for the first
deployment. The estimate grows with every game of a match, and a Lambda cold
start adds about 0.6–1.5 s to the affected command.

### Improvements by expected payoff

| # | Change | Effect per command | Effort and trade-offs |
|---|---|---|---|
| 1 | **Return history pages with `read`.** The Lambda follows the history chain of every game and returns the pages in the `read` response. | Lease load becomes 1 request instead of 1 + pages. Removes the per-game growth of the load, about 15–20 ms per page. | Contract change in GammonX.Models, the Lambda and DistMatchSessionRepository. A long match may exceed the 6 MB Lambda response limit, so the response needs a size budget, with `read-history` as the fallback for pages beyond it. |
| 2 | **Stage history pages within `commit`.** The commit carries its new pages, usually one, and writes them in the same DynamoDB transaction as the snapshot. | Commit becomes 1 request instead of 2, saving about 25–40 ms. Page checks and storage become atomic with the commit. | Must stay within the transaction limits of 4 MB and 100 items. Two pages per commit are common and fit; larger page sets need a size guard. Removes `write-history`. |
| 3 | **Skip the load on the hot path.** The game server keeps the last committed snapshot and revision per match and commits against them optimistically. It reloads only on a revision conflict or a cache miss. | Most commands need 1 request, the commit. | Needs memory management per match on each game server. Commands that reach a different game server than the previous one still load. Builds on the existing revision fencing. |
| 4 | **Batch the reads inside the Lambda.** Read the head, receipt, previous revision and lobby with `BatchGetItem` or in parallel, instead of one after another. Check referenced pages the same way. | Saves a few sequential DynamoDB round trips per request, roughly 5–20 ms per commit. | Internal to GammonX.DynamoDb; no contract change. |
| 5 | **Avoid cold starts.** Use provisioned concurrency for the session Lambda, and ReadyToRun or Native AOT for its package. | Removes 0.6–1.5 s spikes on affected commands. | Provisioned concurrency has a constant cost; AOT needs trimming-safe serialization. |
| 6 | **Call DynamoDB directly from the game server.** Run the session repository logic in-process on ECS instead of behind API Gateway and Lambda. | Removes the gateway and Lambda hop, about 20–40 ms per request. | Architectural change. Gives up the IAM-authorized gateway boundary and moves table access rights to the game service task role. |
| 7 | **Append-only history pages.** Link the pages of a game from newest to oldest, and write only the events added since the last commit as a small new page. | Commits write a few events instead of the whole running page (up to 1,024 events). Removes the allocation growth of long games (4.3 MB per turn with 1,000 events). | Today a page's address includes its successor and pages fill from the oldest event. So every commit rewrites the running page, and a game that spans several pages re-addresses all of them. More, smaller pages make item 1 more important. |

Items 1 and 2 together reduce a command from four requests to two. In a
match's later games the saving is larger, because the per-game history reads
disappear. Item 3 on top of them leaves about one request per command. Measure
on a real AWS stage before and after each change; the harness needs an option
to sign with real AWS credentials for that.
