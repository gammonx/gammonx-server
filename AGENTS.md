# AGENTS.md

## General Directive

1. Work in phases with clear “Done when” criteria. After each phase: results, open issues, next steps—so that a simple “continue” is all that’s needed.
2. For long-running processes (tests, builds, benchmarks), report the status without being asked. Set time limits and abort stalled processes yourself.
3. Consistently remove dead code, legacy code, and their tests. No backward compatibility for code that hasn’t been deployed yet, unless I specifically request it.
4. If an instruction is meant to be permanent, suggest adding it to AGENTS.md.
5. “Done” means: a build with no warnings and fast tests passing. Run the full suite (LOCAL and DISTRIBUTED) only upon request or after approval.
6. Keep new test coverage concise and targeted, unless I request more.
7. Before you start: State your assumptions regarding the target branch, ticket, target audience, and tool in a single sentence. If any of these are unclear, ask first.
8. Plans, reviews, and decisions belong in a Markdown file with checkboxes. If I’m away, make the decision yourself and note every decision there.

Translated with DeepL.com (free version)

## Solution overview

This overview covers production assemblies only. Put code in the project that
owns the responsibility, and use that project's namespace root with
responsibility-specific sub namespaces.

- **`GammonX.Engine`** (`GammonX.Engine.*`): game rules and state, legal move
  generation, dice services, and engine-level history. Also the precomputed
  board geometry and read-once `BoardView` used by the Mars features, and the
  position key and `PositionIndex` used for board equality and position
  deduplication.
- **`GammonX.Models`** (`GammonX.Models.*`): shared contracts, payloads and data
  models, enums, helpers, and history types consumed across projects.
- **`GammonX.Server`** (`GammonX.Server.*`): main game-server host, including
  HTTP APIs, SignalR hub, matchmaking, match/session lifecycle, bot integration,
  and provider wiring.
- **`GammonX.DynamoDb`** (`GammonX.DynamoDb.*`): DynamoDB item formats and
  mappings, repositories, table services, and statistics aggregation.
- **`GammonX.Lambda`** (`GammonX.Lambda.*`): Lambda startup and function
  composition, API Gateway and SQS handlers, and event/request orchestration.
- **`GammonX.Mars.NN`** (`GammonX.Mars.NN.*`): runtime-independent bot
  evaluation: feature extraction, evaluation models and services, weights, net
  metadata, the batching `BatchedNeuralEvalService` and the
  `INetInferenceBackend` abstraction. No TorchSharp or ONNX Runtime dependency.
- **`GammonX.Mars.NN.TorchSharp`** (`GammonX.Mars.NN.TorchSharp.*`): TorchSharp
  net definitions (`INetModel`, `DefaultNet`, `FevgaNet`, `PlakotoNet`), `.dat`
  persistence and the TorchSharp inference backend; used for training.
- **`GammonX.Mars.NN.Onnx`** (`GammonX.Mars.NN.Onnx.*`): ONNX Runtime inference
  backend for `.onnx` models converted by
  [`scripts/mars-onnx-export`](scripts/mars-onnx-export/README.md); used by
  Mars.Server.
- **`GammonX.Mars.Server`** (`GammonX.Mars.Server.*`): HTTP hosting and API
  contracts/controllers for Mars bot inference, including the embedded ONNX
  models and runtime setup.
- **`GammonX.Diagnostics`** (`GammonX.Diagnostics.Engine`,
  `GammonX.Diagnostics.Server`): metrics and instrumentation for the game
  engine and game server. Keep telemetry concerns here rather than in domain
  logic.

Use the namespace that reflects the code's responsibility: for example,
`GammonX.Models.Contracts` for shared contracts, `GammonX.Server.Services` for
game-server services, and `GammonX.DynamoDb.Repository` for persistence
repositories. The project/assembly that compiles a type is its ownership
boundary; a namespace name alone does not determine the assembly. For example,
`HistoryEventType` is compiled by `GammonX.Models` while using the existing
`GammonX.Engine.History` namespace.

### Technical
- .net 10 sdk as prerequisite
- dependency versions in `src/GammonX/Directory.Build.props`

### Documentation

- [`README.md`](README.md) is the repository entry point for project setup and
  common build information.
- [`docs/`](docs/) contains the main system and operational documentation:
  - [`matchmaking-lobby.md`](docs/matchmaking-lobby.md) describes matchmaking
    and lobby life cycles for both local and distributed providers.
  - [`disconnect.md`](docs/disconnect.md) describes SignalR connection and
    disconnect handling in both providers.
  - [`dynamodb-storage-table.md`](docs/dynamodb-storage-table.md) documents the
    durable storage table schema and access patterns.
  - [`dynamodb-cache-table.md`](docs/dynamodb-cache-table.md) documents the
    cache table schema, including tickets, lobbies, sessions, and deadlines.
  - [`match-analysis.md`](docs/match-analysis.md) specifies the match
    analysis: scope, decision grading, error rate, luck, statistics,
    visibility and architecture.
  - [`poc/*.md`] contains temporary files, todos, implementation plans and specification which will be removed or migrated in the future. Do not relate to these documents.
- [`src/GammonX/`](src/GammonX/) also contains subsystem-specific READMEs,
  including Lambda, performance tooling, Mars training, and individual Mars
  neural-net models. Keep subsystem-only details close to their owning project.
- [`scripts/mars-onnx-export/README.md`](scripts/mars-onnx-export/README.md)
  documents the `.dat` to `.onnx` model conversion, the ONNX model contract and
  the model promotion workflow.

#### Keeping documentation current

- Treat implementation and configuration as the source of truth. When a change
  affects behavior, APIs or data contracts, configuration, defaults, lifecycle,
  or operational procedures, update the relevant documentation in the same
  change.
- Put each fact in its most relevant canonical document and link to it from
  related guides rather than copying the same explanation. Update links and
  references when files, symbols, routes, or configuration names change.
- Keep current-behavior guides factual. Mark future work and known gaps
  explicitly, and update plan checkboxes or handover notes only after the work
  is implemented and verified.
- Keep examples, commands, environment-variable names, defaults, and timing
  values synchronized with the code. Prefer runnable commands and relative
  Markdown links for repository files.
- For documentation-only changes, review the diff, verify affected relative
  links and examples, and run `git diff --check`. Run documentation-specific
  checks if available; do not run builds or tests unless the change affects
  executable code or a documentation check requires it.

## Build and test command
- build solution
`dotnet build src/GammonX/GammonX.sln`
- build one affected project and its dependencies
`dotnet build src/GammonX/GammonX.Engine/GammonX.Engine.csproj`
- run one relevant test assembly
`dotnet test src/GammonX/{test-project-name}/{test-project-name}.csproj`
- run one relevant test class
`dotnet test src/GammonX/GammonX.Engine.Tests/GammonX.Engine.Tests.csproj --filter "FullyQualifiedName~MoveGenerationCancellationTests"`
- run one area of the integration tests; start only the containers the area
  needs (see [Integration test project](#integration-test-project))
`dotnet test src/GammonX/GammonX.Integration.Tests/GammonX.Integration.Tests.csproj --filter "FullyQualifiedName~GammonX.Integration.Tests.Distributed"`
- run the fast test suite (every test project except `GammonX.Integration.Tests`,
  which the solution filter leaves out entirely; needs no running services)
`dotnet test src/GammonX/GammonX.FastTests.slnf`
  - add every new production or test project except integration test projects
    to `src/GammonX/GammonX.FastTests.slnf`
- run the full test suite only on demand or after the user approved it:
  1. check that Docker is running
  `docker info`
  2. start the required containers
  `docker compose up -d game-service mars-service wildbg-service aws-stack-local dynamodb-local --build`
     - compose stops at the first image that fails to build. If one service
       fails (for example `wildbg-service`), start the others in a separate
       `docker compose up -d ... --build` call, and report the tests that need
       the missing service as not runnable instead of failing.
  3. run the full solution test suite
  `dotnet test src/GammonX/GammonX.sln`
  - with `GAME_SERVICE__CACHE_TYPE=DISTRIBUTED` in `GammonX.Server/.env.local`,
    run the test projects one after another; in parallel they overload
    DynamoDB Local and cache requests time out
  `dotnet test src/GammonX/GammonX.sln -m:1`
- check the tracked diff for whitespace errors and conflict markers
`git diff --check`

## Code style guidelines
- see `src/GammonX/.editorconfig` for existing style guidance
- align with the existing code style
- use `{}` brackets for `if`, `foreach` and other statements
- use blank lines to differentiate logical blocks with the aim to increase readability
- document public facing interfaces, properties and classes. Only consider it for added or changed APIs. Always document the full API definition including parameters and return value. Always apply `<inheritdoc />` if applicable
- write method always with a `{..}` body
- format classes in this order private fields, public properties, constructors, public methods, internal methods, private methods
- property documentation must always start with `Gets` or `Gets or sets` depending on the getter/setter
- comment non-obvious constraints and reasoning in complex code; avoid restating the implementation. XML documentation belongs on public APIs. Use concise inline comments for: non-obvious implementation constraints and flows; do not duplicate long-form architecture or operational guides in code comments.
- apply the AAA (Arrange, Act, Assert) pattern for unit tests
- never use local time, always use UTC time. `DateTime.UtcNow` or `DateTimeOffset.UtcNow`
- avoid object instantiation inside method calls. Create separate variables with a meaningful name.
- if possible, try to create a variable with a meaningful name for a boolean condition instead of inlining it into an if condition.

## Test architecture

### Dedicated test projects
- each production assembly `GammonX.{Name}` has at most one dedicated test
  project `GammonX.{Name}.Tests`. It references only `GammonX.{Name}` and
  assemblies that `GammonX.{Name}` already references (directly or
  transitively). Test-only packages such as xUnit, Moq,
  `Microsoft.AspNetCore.Mvc.Testing` or `Amazon.Lambda.TestUtilities` are
  allowed. Example: `GammonX.Lambda.Tests` must not reference `GammonX.Server`.
- dedicated test projects run fast and independent of the environment: no
  Docker containers, DynamoDB Local, LocalStack, bot services (wildbg, mars),
  AWS accounts or other network endpoints. In-process hosts
  (`WebApplicationFactory`) and in-process substitutes such as
  `SimpleBotService` or a mocked `IAmazonDynamoDB` are fine.

### Integration test project
- `GammonX.Integration.Tests` contains every test that breaks one of the rules
  above: tests that combine several production assemblies outside a single
  dependency chain, and tests that need a running container or cloud resource.
- the first folder level names the area, deeper folders mirror the production
  namespace of the code under test:
  - `Distributed/`: distributed matchmaking and session tests across
    `GammonX.Server`, `GammonX.Lambda` and DynamoDB Local.
  - `DynamoDb/`: `GammonX.DynamoDb` repository round trips against DynamoDB.
  - `Lambda/`: `GammonX.Lambda` handlers and startup against DynamoDB.
  - `Server/`: `GammonX.Server` against the wildbg/mars containers or the AWS
    stack.
- when a test class mixes environment-independent and environment-dependent
  tests, split it: keep the independent tests in the dedicated project and
  move the others into the mirrored namespace of `GammonX.Integration.Tests`
  with the same class name.
- configuration for the integration tests lives in
  `GammonX.Integration.Tests/.env` (template) and the git ignored
  `GammonX.Integration.Tests/.env.local`.
- prerequisites per area (`docker compose` service names; the integration
  `.env.local` must point at them):

  | Area | Containers | Notes |
  | --- | --- | --- |
  | `DynamoDb` | `dynamodb-local` | |
  | `Lambda` | `dynamodb-local` | handlers run in process; the cache table is only created with `AWS__CACHE_TYPE=DISTRIBUTED` |
  | `Server` | `mars-service` (`localhost:8083`), `wildbg-service` (`localhost:8082`), `aws-stack-local` (SQS, `localhost:4566`) | `BotServiceTests` need both bots, `WorkerQueueServiceTests` need SQS; the `ApiGatewayRepositoryTests` are skipped (they need seeded data behind the LocalStack API Gateway) |
  | `Distributed` | `dynamodb-local`, `aws-stack-local` | the tests configure `GAME_SERVICE__CACHE_TYPE=DISTRIBUTED` themselves |

### Shared test code
- test helpers needed by a dedicated test project and by
  `GammonX.Integration.Tests` stay in the dedicated test project and are linked
  as source into the integration project
  (`<Compile Include="..\GammonX.Server.Tests\Utils\SessionUtils.cs" Link="Shared\Server\Utils\SessionUtils.cs" />`).
  Do not add project references between test projects.
- when a production assembly must expose internals to the linked helpers, add
  `GammonX.Integration.Tests` to its `InternalsVisibleTo` items.

### Folders and namespaces
- every test file lives in a subfolder that mirrors the production namespace or
  feature folder of the code under test, and its namespace matches the folder
  path. Example: `BotServiceTests` for `GammonX.Server.Bot` belongs to
  `GammonX.Server.Tests/Bot/` in `GammonX.Server.Tests.Bot`.
- only tests for types in a production assembly's root namespace (for example
  `GammonX.Models.GameResultModel`) and test infrastructure such as xUnit
  collection definitions or linked shared tests stay at the project root.
- helpers go into `Utils/`, `Helper/`, `Stubs/`, `Data/` or `TestData/`.
- avoid folder names that shadow types or namespaces used by the tests, for
  example `Hub` next to SignalR's `Hub` type; `GammonX.Server.Tests` uses
  `Hubs/` for its in-process hub and host tests.

## Testing instructions
- keep test execution scope relevant to the applied changes. Do not execute the whole solution test suite by default.
- look for existing coverage first. Extend relevant test classes; add focused test cases when needed.
- for shared-library changes, also run relevant tests in consuming projects when behavior or contracts change.
- place new tests according to [Test architecture](#test-architecture). Run the
  affected `GammonX.Integration.Tests` area only when the change affects
  cross-assembly or external integration behavior and its prerequisites are
  available; otherwise report that it was not run.

## Security considerations
- avoid reading credential files or printing secrets. If an authentication token is inadvertently encountered, notify the user without reproducing its value.

## Implementation Strategies
- do not introduce backward compatibility when introducing breaking changes. Always ask first before doing it.

## Removing obsolete code
- when a change makes code unused or obsolete, remove it in the same change. This includes types, members, parameters, contract fields, configuration, and branches that can no longer be reached.
- remove the tests that only exercise the removed code. Adapt tests that also cover remaining behavior so they keep verifying it.
- before finishing, search code, tests, scripts, and documentation for remaining references, and update documentation that describes the removed behavior.
- do not keep obsolete code for compatibility; follow the backward-compatibility rule under Implementation Strategies.