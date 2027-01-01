# mcp-library — conventions for Claude Code

A .NET 10 service that ingests EPUB and PDF books into PostgreSQL + pgvector and exposes hybrid search to agents over MCP and to people in a web UI. The design is in `local-docs/mcp-library — design plan.md` and the step-by-step build order in `local-docs/EXECUTION-PLAN.md`; that folder is git-ignored and exists only on the development machine. When a decision in the design plan turns out wrong, change the plan document first, then the code.

## Code

- .NET 10, C# 14, `Nullable` and `TreatWarningsAsErrors` on; file-scoped namespaces; `record` for DTOs and options.
- Dependency rule: `Library.Core` references nothing in the solution. `Library.Infrastructure` references `Core`. `Library.Ingest`, `Library.Mcp` and `Library.Web` reference both and own only composition and I/O wiring. Nothing references `Ingest`, `Mcp` or `Web`; the web UI searches through `SearchService`, not through MCP.
- Data access is Dapper + hand-written SQL via Npgsql; no EF Core, no repository-over-repository layers. Schema changes are DbUp migrations embedded in `Library.Infrastructure`, and every migration stays compatible with the previous release (add first, remove a release later), because a rolled-back host keeps the newer schema.
- Only the MCP server and the writing ingest commands (`add`, `index`, `reindex`, `generate-index`, `remove`, `worker`) apply migrations. `status`, `search`, `eval` and `usage` never do: they stop on an older schema and warn on a newer one. `init`, `gpus`, `mdns`, `convert` and `resplit` have no database at all; the last two write `md/` only. `Library.Web` never migrates either: until the schema is current it shows only the Status page. No command touches the database before its arguments are parsed.
- Whatever writes to the shelf holds the advisory lock `PipelineLock`: the writing commands, and `ingest worker` for each job from `ingest_job`. `add` and the worker share `IngestPipeline`; there is no second implementation.
- One public abstraction per concern (`IEmbeddingClient`, `IRerankClient`, `ISearchBackend`, `ILibraryStore`, `IConverter`, `ITokenCounter`); implementations are `internal sealed`.
- Configuration through `IOptions<T>` with `ValidateOnStart`; no static config access. Secrets only from environment variables; `.env` is git-ignored, `example.env` is not.
- Logging via `ILogger` with structured properties; traces and metrics via OpenTelemetry with the OTLP exporter.
- Comments only where they carry information the code cannot: a non-obvious constraint, a reason, a reference. No comments that restate the code, no XML doc on internal members.

## Packages

- Central Package Management: versions live in `Directory.Packages.props` only. Add packages with `dotnet add <project> package <name>`, never by editing XML by hand.
- After any package change run `dotnet run tools/third-party-notices.cs` and commit `THIRD-PARTY-NOTICES.md` with it; CI checks it.
- `ModelContextProtocol*` is pinned exactly and bumped deliberately.

## Tests

- Every MCP tool and CLI command has an integration test before it is considered done.
- `Library.Core.Tests`: pure, no I/O. `Library.Infrastructure.Tests`: real Postgres via Testcontainers (`pgvector/pgvector:0.8.7-pg17-bookworm`, the image of the compose file). `Library.Mcp.Tests`: in-process MCP client over `WebApplicationFactory`. `Library.Web.Tests`: the real host over `WebApplicationFactory`, on a Kestrel socket for uploads.
- Test categories: `Converter` (needs `pandoc`, `pdftotext` or `marker_single` on PATH; each test names the tool it needs and skips without it), `Eval` (retrieval quality, needs the running stack and indexed books). CI runs everything except `Eval`: it installs pandoc and `pdftotext` and names them in `LIBRARY_TEST_REQUIRED_TOOLS`, so a test that needs one of them fails there instead of skipping; the marker tests skip.
- Fixtures under `tests/fixtures/` and the books in the screenshots under `docs/images/` are public-domain only. Commercial book content never enters the repository.

## Running locally (node A, Windows)

- Stack: `docker compose up -d` in `deploy/`, with `COMPOSE_FILE=docker-compose.yml,docker-compose.local.yml,docker-compose.dev.yml` and `LIBRARY_VERSION=dev` in `deploy/.env`. The local override pins the TEI GPU by UUID through `CUDA_VISIBLE_DEVICES`; Docker Desktop's WSL 2 backend ignores `device_ids`.
- Data root is `C:\data\library` locally and `/data/library` in containers; paths stored in the database are relative with forward slashes.
- Ingest runs inside the `library-ingest` container (`docker compose run --rm library-ingest <command>` in `deploy/`), which bundles `pandoc`, `marker` and `pdftotext`; marker's models run on the CPU. `library-worker` is the same image; it gets the GPUs for `nvidia-smi` only. Node B (the Linux server) is reached by IP over ssh and runs a published release, upgraded as the README describes; it never builds from source.

## Git

- Commit per phase step with a message naming the step. No commit touches `/data/library`.
- A change that people who run the library will notice gets a line in `CHANGELOG.md`, in plain words, under `## Unreleased`; before a tag that heading becomes `## v<version> (<date>)`. The release notes are made from it.
- Commit messages contain only the message: no trailers, signatures or generated-by footers.
