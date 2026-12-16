# mcp-library

A .NET 10 service that ingests a personal collection of technical books (EPUB and PDF), stores them as section-level chunks with embeddings in PostgreSQL + pgvector, and exposes hybrid search and full-section reading to agents over MCP (Streamable HTTP).

- Conventions for coding sessions: [`CLAUDE.md`](CLAUDE.md)
- The design plan and execution plan are kept outside the repository.

## Layout

```text
src/Library.Core            domain, contracts, chunking (no I/O)
src/Library.Infrastructure  Postgres store and migrations, TEI clients, converters, Markdown parsing
src/Library.Ingest          CLI: convert | index | reindex | status
src/Library.Mcp             MCP server (ASP.NET Core, Streamable HTTP)
tests/                      unit, integration (Testcontainers) and MCP contract tests
deploy/                     docker compose for the server side
tools/                      conversion base image (pandoc + marker)
```

## Quick start

```bash
cp deploy/.env.example deploy/.env          # fill in PG_PASSWORD and LIBRARY_TOKEN
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml up -d
dotnet test
```

## Converting books

Drop EPUB and PDF files into `<data root>/raw` and run the ingest CLI. Conversion writes one Markdown file per chapter, an `assets/` folder and a `book.json` manifest under `<data root>/md/<slug>/`; a file whose hash already has a manifest is skipped.

```bash
# inside the ingest container (pandoc and marker bundled, GPU for marker)
docker build -f tools/convert.Dockerfile -t mcp-library/convert:local tools
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml --profile ingest run --rm library-ingest convert
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml --profile ingest run --rm library-ingest status

# on a machine with pandoc installed (EPUB only; PDFs need marker)
dotnet run --project src/Library.Ingest -- convert C:/data/library/raw
```

## Indexing

`index` cuts every converted chapter into section-level chunks (600 tokens target, 1,000 maximum, never inside a code block or table unless that block alone is over the maximum, in which case it is cut by lines and re-fenced), embeds them with bge-m3 through TEI and upserts them into Postgres. Chunks are addressed by book, chapter and position, and compared by content hash, so a re-run embeds only text that changed. `reindex --reason chunker|model` drops everything and rebuilds. `status` shows, per book, what has been converted and what the index holds.

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml --profile ingest run --rm library-ingest index
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml --profile ingest run --rm library-ingest status
```

## Searching

`search` runs the same retrieval the MCP tool will use: the query is embedded, one SQL round trip returns the 50 nearest chunks by cosine distance (HNSW) and the 50 best full-text matches (`websearch_to_tsquery`, so quotes, `-term` and `OR` work), the two lists are fused by reciprocal rank fusion, the top 20 go through the bge-reranker-v2-m3 cross-encoder, and the best `--top` hits come back with an excerpt. `--mode dense|lexical` and `--no-rerank` isolate one channel for comparison.

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml --profile ingest run --rm library-ingest search "how does reciprocal rank fusion combine result lists" --book my-book --top 5
```

### Measuring retrieval quality

`dotnet test --filter Category=Eval` scores every mode over a query set that lives outside the repository at `<data root>/eval/queries.json` (it names the books on your shelf). Each entry is a query with the book slug and the chapter, or a list of acceptable chapters, that should come first:

```json
[
  { "query": "what is reciprocal rank fusion", "book": "my-book", "chapter": 10 },
  { "query": "which model should I pick", "book": "my-book", "chapters": [1, 17] }
]
```

The test prints the top-3 chapter hit rate, MRR and p50/p95 latency per mode, lists every query that some mode did not rank first, writes the same report to `<data root>/eval/last-report.txt`, and fails when hybrid with rerank hits fewer than 85 % of queries, loses to dense-only on MRR, or exceeds 400 ms at p95. It needs the live stack: `PG_CONNECTION`, `Library__DataRoot`, `Models__EmbedUrl` and `Models__RerankUrl`.

Book content never enters this repository.

## Generating the index

`generate-index` writes `index/INDEX.md` under the data root: every indexed book with its chapters and a one-line summary per chapter. The `library://index` resource serves that file as soon as it exists. Summaries come from any OpenAI-compatible chat endpoint, normally LiteLLM in front of a local model:

```bash
# in deploy/.env
LITELLM_URL=http://litellm:4000/v1/
LITELLM_MODEL=<model name as the endpoint knows it>
LITELLM_API_KEY=<optional>

docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml --profile ingest run --rm library-ingest generate-index
```

Each summary is cached under `index/cache/<sha256 of the chapter text>.txt`, so re-running after a re-index only summarises chapters whose text changed; `--force` asks the model again for everything and `--book <slug>` limits the model calls to one book while the file still covers the whole shelf. A chapter the model fails on is listed without a summary, the command exits 1, and the next run retries only that chapter. The prompt sends the chapter's heading outline in full and its text cut to `Summaries:MaxInputTokens` (12 000 by default).

## Serving the library over MCP

`library-mcp` exposes four tools (`search_library`, `read_section`, `get_toc`, `list_books`) and one resource (`library://index`) over MCP Streamable HTTP at `/mcp`. Every request must carry `Authorization: Bearer <LIBRARY_TOKEN>` from `deploy/.env`; `GET /healthz` is open and reports Postgres and both TEI servers.

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml up -d library-mcp
curl -s http://localhost:8321/healthz
```

Register it in Claude Code (replace the token with the value from `deploy/.env`):

```bash
claude mcp add --transport http library http://localhost:8321/mcp --header "Authorization: Bearer <LIBRARY_TOKEN>"
```

The server's instructions, sent to the client on every session, list the indexed books with authors and year and tell the model to search the library before the web for anything those books could cover. The list is re-read from the database at most once a minute, so a newly indexed book appears without a restart. If a client ignores server instructions, put the same rule in its own prompt or `CLAUDE.md`: "For questions about <your topics>, call the library's `search_library` before searching the web."

Tool arguments are camelCase (`topK`, `fromChunk`, `headingPath`, `maxTokens`). Results come back as structured JSON; `read_section` carries the chapter Markdown with a `<!-- chunk N · heading path -->` comment per chunk and `truncatedAtChunk` when the token budget cut it short.

Traces and metrics are exported over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set; the `Library` meter records `library.search.duration` and `library.rerank.duration`.

## Deploying to the server

The base compose file is the server stack. Everything host-specific is in `deploy/.env`: `LIBRARY_DATA_ROOT` and `TEI_MODELS` for the two directories, `TEI_GPU` as a UUID from `nvidia-smi -L`, `BIND_ADDRESS` for the interface the MCP server and TEI listen on, and `PG_BIND_ADDRESS`, which stays on loopback unless a workstation runs the evaluation against the server. A fresh server starts from a backup rather than from re-indexing:

```bash
git clone https://github.com/mtomorowicz/mcp-library && cd mcp-library
cp deploy/.env.example deploy/.env && $EDITOR deploy/.env
docker compose -f deploy/docker-compose.yml up -d postgres
docker cp library-<stamp>.dump mcp-library-postgres-1:/tmp/ && docker exec -e PGPASSWORD=<PG_PASSWORD> mcp-library-postgres-1 pg_restore -U library -d library --no-owner /tmp/library-<stamp>.dump
docker compose -f deploy/docker-compose.yml up -d
```

The migration runner sees the restored `schemaversions` table and applies nothing. Clients then point at `http://<server>:8321/mcp`.

## Operations

**Backups.** The `backup` service dumps the database every night at `BACKUP_HOUR` UTC with `pg_dump --format custom` to `/data/library/backups/library-<utc timestamp>.dump` and deletes dumps older than `BACKUP_KEEP_DAYS` (14). The raw and Markdown trees are plain files and belong in the host backup. To dump right now, or before a risky change:

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml run --rm backup once
```

**Restore drill.** Restore into a scratch database first, compare counts with the live one, then swap only if they agree:

```bash
docker cp /data/library/backups/library-<stamp>.dump mcp-library-postgres-1:/tmp/restore.dump
docker exec -e PGPASSWORD=<PG_PASSWORD> mcp-library-postgres-1 sh -c '
  psql -U library -d postgres -c "CREATE DATABASE library_restore" &&
  pg_restore -U library -d library_restore --no-owner /tmp/restore.dump &&
  psql -U library -d library_restore -c "select count(*) books from book" -c "select count(*) chunks from chunk"'
```

A lost database can also be rebuilt from `md/` with `reindex --reason chunker`; for a shelf of this size that takes minutes, not hours.

**Switching the embedding model.** `EMBED_MODEL` in `deploy/.env` drives both the TEI container and the model name recorded on every book. Change it, recreate the embedding server, and rebuild every vector:

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml up -d --force-recreate tei-embed
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml --profile ingest run --rm library-ingest reindex --reason model
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml restart library-mcp
```

The schema column is `halfvec(1024)`, so the new model must produce 1024 dimensions; the hosts refuse to start otherwise. Search results are wrong between the first and second step, so do it in a quiet moment.

**Metrics and dashboard.** Add `deploy/docker-compose.observability.yml` to start an OpenTelemetry collector, Prometheus (90 days) and Grafana on port 3000 (user `admin`, password `GRAFANA_ADMIN_PASSWORD`). The `mcp-library` dashboard is provisioned from `deploy/grafana/dashboards/library.json`: search latency p50/p95 by mode, rerank latency, chunks per book, queries in the last 24 hours and per hour. Without that file `library-mcp` exports nothing.

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml -f deploy/docker-compose.observability.yml up -d
```

On a host that already has Prometheus and Grafana, use `deploy/docker-compose.metrics-export.yml` instead: it adds only the collector and publishes the scrape endpoint on `METRICS_BIND_ADDRESS:8889`. Add a scrape job for it and copy `deploy/grafana/dashboards/library.json` into that Grafana's provisioned dashboard folder; the dashboard chooses its Prometheus datasource through a template variable, so the datasource uid does not matter.

**Retrieval evaluation from a workstation.** The `Eval` test category runs against whichever stack the environment points at, so from node A against node B:

```bash
PG_CONNECTION="Host=nodeb;Port=5433;Database=library;Username=library;Password=<PG_PASSWORD>" \
Library__DataRoot=C:/data/library Models__EmbedUrl=http://nodeb:8081 Models__RerankUrl=http://nodeb:8082 \
dotnet test tests/Library.Infrastructure.Tests -c Release --filter "Category=Eval"
```

The evaluation set under `<data root>/eval/queries.json` has to exist on the machine running the test; the report lands next to it.

**Full rebuild.** `reindex --reason chunker` drops every chunk and rebuilds from `md/` unattended; afterwards `status` must show no missing chapters and `generate-index` reports every chapter as cached, because the chapter text did not change.
