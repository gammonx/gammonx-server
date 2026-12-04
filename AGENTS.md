# AGENTS.md

## Solution overview

This overview covers production assemblies only. Put code in the project that
owns the responsibility, and use that project's namespace root with
responsibility-specific subnamespaces.

- **`GammonX.Engine`** (`GammonX.Engine.*`): game rules and state, legal move
  generation, dice services, and engine-level history.
- **`GammonX.Models`** (`GammonX.Models.*`): shared contracts, payloads and data
  models, enums, helpers, and history types consumed across projects.
- **`GammonX.Server`** (`GammonX.Server.*`): main game-server host, including
  HTTP APIs, SignalR hub, matchmaking, match/session lifecycle, bot integration,
  and provider wiring.
- **`GammonX.DynamoDb`** (`GammonX.DynamoDb.*`): DynamoDB item formats and
  mappings, repositories, table services, and statistics aggregation.
- **`GammonX.Lambda`** (`GammonX.Lambda.*`): Lambda startup and function
  composition, API Gateway and SQS handlers, and event/request orchestration.
- **`GammonX.Mars.NN`** (`GammonX.Mars.NN.*`): neural-network models, feature
  extraction, weights, and bot evaluation services.
- **`GammonX.Mars.Server`** (`GammonX.Mars.Server.*`): HTTP hosting and API
  contracts/controllers for Mars bot inference, including runtime setup.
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
    and lobby lifecycles for both local and distributed providers.
  - [`disconnect.md`](docs/disconnect.md) describes SignalR connection and
    disconnect handling in both providers.
  - [`dynamodb-storage-table.md`](docs/dynamodb-storage-table.md) documents the
    durable storage table schema and access patterns.
  - [`dynamodb-cache-table.md`](docs/dynamodb-cache-table.md) documents the
    cache table schema, including tickets, lobbies, sessions, and deadlines.
  - [`poc/*.md`] contains temporary files, todos, implementation plans and specification which will be removed or migrated in the future. Do not relate to these documents.
- [`src/GammonX/`](src/GammonX/) also contains subsystem-specific READMEs,
  including Lambda, performance tooling, Mars training, and individual Mars
  neural-net models. Keep subsystem-only details close to their owning project.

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

## Testing instructions
- keep test execution scope relevant to the applied changes. Do not execute the whole solution test suite by default.
- look for existing coverage first. Extend relevant test classes; add focused test cases when needed.
- for shared-library changes, also run relevant tests in consuming projects when behavior or contracts change.

## Security considerations
- avoid reading credential files or printing secrets. If an authentication token is inadvertently encountered, notify the user without reproducing its value.

## Implementation Strategies
- do not introduce backward compatibility when introducing breaking changes. Always ask first before doing it.

## Removing obsolete code
- when a change makes code unused or obsolete, remove it in the same change. This includes types, members, parameters, contract fields, configuration, and branches that can no longer be reached.
- remove the tests that only exercise the removed code. Adapt tests that also cover remaining behavior so they keep verifying it.
- before finishing, search code, tests, scripts, and documentation for remaining references, and update documentation that describes the removed behavior.
- do not keep obsolete code for compatibility; follow the backward-compatibility rule under Implementation Strategies.