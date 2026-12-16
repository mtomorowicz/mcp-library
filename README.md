# mcp-library

A .NET 10 service that ingests a personal collection of technical books (EPUB and PDF), stores them as section-level chunks with embeddings in PostgreSQL + pgvector, and exposes hybrid search and full-section reading to agents over MCP (Streamable HTTP).

- Conventions for coding sessions: [`CLAUDE.md`](CLAUDE.md)
- The design plan and execution plan are kept outside the repository.

## Layout

```text
src/Library.Core            domain, contracts, chunking (no I/O)
src/Library.Infrastructure  Postgres store and migrations, TEI clients, converters, Markdown parsing
src/Library.Ingest          CLI: convert | index | reindex | status | search | eval | generate-index | remove
src/Library.Mcp             MCP server (ASP.NET Core, Streamable HTTP)
scripts/                    runner scripts, each as .sh and .ps1: stack, ingest, add-books, build-images, backup, health, register-claude, eval-remote
tests/                      unit, integration (Testcontainers) and MCP contract tests
deploy/                     compose files, backup script, collector/Prometheus/Grafana configs and the dashboard
tools/                      conversion base image (pandoc + marker)
```

## Quick start

```bash
cp deploy/.env.example deploy/.env   # PG_PASSWORD, LIBRARY_TOKEN; on a workstation also TEI_GPU_UUID, LIBRARY_DATA_ROOT and COMPOSE_OVERRIDES=docker-compose.local.yml
scripts/build-images.sh              # conversion base image once (about 14 GB), then the two application images
scripts/stack.sh up                  # Postgres, both TEI servers, the MCP server; waits until healthy
scripts/stack.sh status
dotnet test
```

Every script exists twice, `scripts/*.sh` for bash and `scripts/*.ps1` for PowerShell, with the same arguments. They are thin wrappers over `docker compose -f deploy/docker-compose.yml ...`; the override files to add come from `COMPOSE_OVERRIDES` in `deploy/.env`, so the same command works on a workstation and on the server. The local override is for a Windows or Linux workstation with Docker Desktop: named volumes instead of bind mounts and the GPU picked by UUID. `dotnet test` needs Docker for the Testcontainers suites; the `Converter` category additionally needs `pandoc` and `pdftotext` on `PATH`, and `Live` and `Eval` need the running stack and skip otherwise.

## Converting books

Drop EPUB and PDF files into `<data root>/raw` and run the ingest CLI; `convert` takes a path and defaults to that folder. Conversion writes one Markdown file per chapter, an `assets/` folder and a `book.json` manifest under `<data root>/md/<slug>/`; a file whose hash already has a manifest is skipped, and a file that fails is reported with its reason while the rest of the batch continues. Every file is first probed for its identity: EPUB metadata, or for a PDF its Info dictionary plus the ISBNs and the copyright year printed on its first fifteen pages (read with `pdftotext`, which the convert image carries; without it a PDF is known by its Info dictionary alone). A PDF with neither an Info title nor an ISBN is reported as `NeedsMetadata` and skipped, because a title guessed from the first page makes a stray slug; push such a file through on its own with `convert <file> --title "..." --author "..." --slug <slug>` (the overrides apply to a single file). A second copy of a book already on the shelf, by a shared ISBN or by a near-identical title and first author, is reported as `Duplicate ... duplicate of <slug>` and not converted, except that an EPUB of a book held as a PDF replaces it under the same slug (the EPUB conversion is the better one). `--force` converts regardless and gives such a copy a `-2` slug. `--dry-run` probes and reports every file without converting, which is the way to check a folder of PDFs against the shelf before an overnight marker run. EPUBs are converted `Conversion:Parallelism` (8) at a time; PDFs go one by one through marker on the GPU at minutes per book, so prefer EPUB where a book exists in both formats. Front and back matter the table of contents names as such (cover, copyright, about the author, index, licence pages, publisher adverts) is kept as a chapter but not indexed.

The language comes from the EPUB's `dc:language`; when it is missing, and for PDFs, a stop-word vote over the text decides and a warning says so, with `en` when undecided. It is written to `book.json` (correct it there if needed) and `index` uses it to pick the PostgreSQL text-search configuration for the book's chunks (`english`, `german`, ... or `simple` for languages PostgreSQL has no stemmer for), so lexical search stems each book in its own language. `status` shows it per book.

```bash
scripts/ingest.sh convert --dry-run        # what would happen: Planned, Unchanged, Duplicate
scripts/ingest.sh convert                  # inside the ingest container: pandoc, marker and pdftotext bundled, GPU for marker
scripts/ingest.sh status

dotnet run --project src/Library.Ingest -- convert <data root>/raw   # on a machine with pandoc installed (EPUB only; PDFs need marker)
```

## Indexing

`index` cuts every converted chapter into section-level chunks (600 tokens target, 1,000 maximum, never inside a code block or table unless that block alone is over the maximum, in which case it is cut by lines and re-fenced), embeds them with bge-m3 through TEI and upserts them into Postgres. Chunks are addressed by book, chapter and position, and compared by content hash, so a re-run embeds only text that changed. `reindex --reason chunker|model` drops everything and rebuilds. `status` shows, per book, what has been converted and what the index holds, and ends with the size of the shelf file `index/INDEX.md` in tokens (it stays one complete file; the plan is to revisit that past 8,000 tokens).

The MCP server records every tool call and every initialize handshake in the `tool_call` table (time, client key, tool, arguments, result size, the books a search matched with their best score, latency), so usage survives restarts and can be queried. Each row also carries the MCP protocol revision the call was made under: 2026-07-28 clients say it in every request's `_meta`, older clients in the `MCP-Protocol-Version` header after their initialize handshake, and failing both the revision the session negotiated at initialize. `usage --since <date>` prints calls per tool per day, calls per protocol version, the top queries, the share of searches followed by a `read_section` in the same session within ten minutes, and the share of sessions that never called a tool. The transport is stateless, so a session is approximated as the calls from one client address and user agent between two initialize handshakes; clients on the 2026-07-28 protocol revision open no handshake, so their calls count but never start a session.

`usage --candidates` turns the logged searches into the next evaluation set: every distinct query that is not in `eval/queries.json` yet becomes a draft entry with `source: "usage"`, printed as JSON on stdout, and a Markdown audit table goes to `eval/candidates-<date>.md`. A `read_section` that followed the search within ten minutes in the same session prefills `accept` with that book and chapter; without one, `accept` stays empty and the note lists the books the search matched, so the draft is not valid until someone has judged it. Hand-written entries carry `source: "manual"` (the default); `eval` reports the production mode per source when both are present.

```bash
scripts/ingest.sh index
scripts/ingest.sh status
scripts/ingest.sh usage --since 2026-12-01
```

## Searching

`search` runs the same retrieval `search_library` uses: the query is embedded, one SQL round trip returns the 50 nearest chunks by cosine distance (HNSW) and the 50 best full-text matches (`websearch_to_tsquery`, so quotes, `-term` and `OR` work), the two lists are fused by reciprocal rank fusion, the top 20 go through the bge-reranker-v2-m3 cross-encoder, and the best `--top` hits come back with an excerpt. `--mode dense|lexical` and `--no-rerank` isolate one channel for comparison.

```bash
scripts/ingest.sh search "how does reciprocal rank fusion combine result lists" --book my-book --top 5
```

### Measuring retrieval quality

`eval` scores every retrieval mode over a query set that lives outside the repository at `<data root>/eval/queries.json` (it names the books on your shelf) and writes an audit report. Each entry is a question with the chapters that count as an answer, anywhere on the shelf; `books` restricts the search when the question is about one book, and an entry with `books` and an empty `accept` counts any chapter of those books:

```json
[
  { "id": "q001", "query": "what is reciprocal rank fusion", "books": null,
    "accept": [ { "book": "my-book", "chapter": 10 }, { "book": "other-book", "chapter": 15 } ], "tags": ["rag"] },
  { "id": "q002", "query": "hyperautomation", "books": ["my-book"], "accept": [], "tags": ["strategy"] }
]
```

```bash
scripts/ingest.sh eval                                   # on the machine running the stack; report at <data root>/eval/reports/<date>.md
scripts/ingest.sh eval --report path.md --top 10 --all-modes
scripts/eval-remote.sh <server> --ablations              # from a workstation against the server (needs dotnet and the server's Postgres port open)
```

Per mode the command prints hit@3 (an accepted chapter among the top 3 hits the agent receives), MRR, how often an accepted book is among the first three books, how often the accepted chapter is among the first three chapters of its book, and p50/p95 latency. The gate is hit@3 ≥ 85 % and p95 ≤ 400 ms on `hybrid+rerank`; everything else is diagnostic. The exit code is 1 when the gate fails. The Markdown report lists the misses and, for every query, the top hits grouped by book with heading path, score and a tick on accepted chapters, so expectations can be re-audited in minutes after a batch of books lands: a query whose "expected" chapter is no longer the only good answer gets more `accept` entries, not a lower score. An entry may carry a `note`; it is printed with the query in every report and, when the query misses, under "Known misses", so an audited and accepted miss stays explained.

`dotnet test --filter Category=Eval` runs the same gate from the test host; both need the live stack through `PG_CONNECTION`, `Library__DataRoot`, `Models__EmbedUrl` and `Models__RerankUrl`.

Book content never enters this repository.

## Generating the index

`generate-index` writes a two-level index under the data root: `index/INDEX.md` holds one line per book (title, authors, year, slug, subject tags and a short summary) and `index/books/<slug>.md` holds a book's summary, publisher's description and every chapter with a one-line summary. The resources `library://index` and `library://index/{slug}` serve those files as soon as they exist. The book summary and tags are also stored in the database with an embedding, so `list_books` can filter by tag. Summaries come from any OpenAI-compatible chat endpoint, normally LiteLLM in front of a local model:

```bash
# in deploy/.env
LITELLM_URL=http://litellm:4000/v1/
LITELLM_MODEL=<model name as the endpoint knows it>
LITELLM_API_KEY=<optional>

scripts/ingest.sh generate-index
```

Each chapter summary is cached under `index/cache/<sha256 of the chapter text>.txt` and each book entry under `index/cache/books/<slug>.json` (keyed by the hash of its input: description, chapter titles and chapter summaries), so re-running after a re-index only summarises what changed; `--force` asks the model again for everything and `--book <slug>` limits the model calls to one book while the shelf file still covers every book. A chapter the model fails on is listed without a summary, a failed book entry keeps the stored one, the command exits 1, and the next run retries only what is missing. The chapter prompt sends the heading outline in full and the text cut to `Summaries:MaxInputTokens` (12 000 by default); the book prompt sends the publisher's description (`dc:description` from the EPUB) and the chapter list.

Tags come from a closed vocabulary in `config/tags.json` next to the binaries (`Summaries:TagsFile` points elsewhere if needed): about 40 subjects in two groups, `AI` (`agents`, `rag`, `evaluation`, `mlops`, ...) and `Software` (`csharp`, `dotnet`, `algorithms`, `data-structures`, `testing`, ...), each with a one-line description the model sees; the group is what the server instructions summarise the shelf by. The model picks one to four tags per book; anything outside the list is dropped. Edit the file to fit your shelf and run `generate-index` again: the book entry's cache key includes the tag list, so every entry is re-tagged without `--force` (which would also redo the chapter summaries).

After an embedding-model switch, `reindex --reason model` also re-embeds the stored book summaries so they live in the same vector space as the chunks.

## Serving the library over MCP

`library-mcp` exposes four tools (`search_library`, `read_section`, `get_toc`, `list_books`) and two resources (`library://index`, the shelf in one line per book, and `library://index/{slug}`, one book with its chapters) over MCP Streamable HTTP at `/mcp`. Every request must carry `Authorization: Bearer <LIBRARY_TOKEN>` from `deploy/.env`; `GET /healthz` is open and reports Postgres and both TEI servers.

```bash
scripts/stack.sh up library-mcp
scripts/health.sh                 # or scripts/health.sh <server> from another machine
```

| Tool | Arguments | Returns |
|---|---|---|
| `search_library` | `query`, `topK` (1–20, default 8), `books` (slugs), `mode` (`hybrid`, `dense`, `lexical`) | ranked hits with book, chapter, heading path, chunk ordinal, score and excerpt, at most `Search:MaxHitsPerBook` (3) per book unless `books` names one book; `booksMatched` lists every book that had a candidate with its best score and hit count |
| `read_section` | `book`, `chapter`, optional `fromChunk`/`toChunk` or `headingPath`, `maxTokens` (default 6 000, max 30 000) | the chapter Markdown, or the requested slice, with `truncatedAtChunk` when cut |
| `get_toc` | `book` | chapters with ordinal, title, tokens and chunk count |
| `list_books` | optional `query` substring, optional `tag` | slug, title, authors, year, tags, summary, chapter count, indexed time |

Errors the model can act on come back as readable tool errors: an unknown slug lists the three nearest, an unknown chapter gives the valid range, and an embedding-server outage says to retry in lexical mode. Reranking is best effort; if the reranker is down the fused order is returned.

Register it in Claude Code; the script takes the token from `deploy/.env` and the host from `BIND_ADDRESS` (or the argument):

```bash
scripts/register-claude.sh <server>          # runs: claude mcp add --transport http library http://<server>:8321/mcp --header "Authorization: Bearer <LIBRARY_TOKEN>"
scripts/register-claude.sh --print <server>  # only prints the command, token masked
```

The server's instructions, sent to the client on every session, give the book count and the subjects on the shelf by tag group (for example "AI (52 books): agents, rag, ..." and "Software (5 books): csharp, algorithms, ..."), tell the model to search the library first for conceptual questions on those subjects and to use the web for current facts, versions and news, state the search-then-read pattern and the citation form, and point at the two resources. They never list titles or per-tag counts, so they stay under 300 tokens however large the shelf grows (a test enforces it). They are re-read from the database at most once a minute, so a newly indexed or tagged book shows up without a restart. If a client ignores server instructions, put the same rule in its own prompt or `CLAUDE.md`: "For conceptual questions about <your topics>, call the library's `search_library` before searching the web; use the web for current facts, versions and news."

Tool arguments are camelCase (`topK`, `fromChunk`, `headingPath`, `maxTokens`). Results come back as structured JSON; `read_section` carries the chapter Markdown with a `<!-- chunk N · heading path -->` comment per chunk and `truncatedAtChunk` when the token budget cut it short.

Traces and metrics are exported over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set; the `Library` meter records the `library.search.duration` and `library.rerank.duration` histograms and the `library.chunks` (per book) and `library.books` gauges.

## Models and clients

Three models do the work, each replaceable through configuration:

| Role | Model | Served by | Setting |
|---|---|---|---|
| Embeddings | `BAAI/bge-m3`, 1,024 dimensions stored as `halfvec`, 8,192-token input window | Hugging Face Text Embeddings Inference (`tei-embed`) on one GPU, pinned by UUID | `EMBED_MODEL` / `Models__EmbedModel`; a change means `reindex --reason model`, and start-up refuses a `Chunking:MaxTokens` larger than the model's window |
| Reranking | `BAAI/bge-reranker-v2-m3` | TEI (`tei-rerank`), same GPU | `Models__RerankUrl`; best effort, the fused order is returned when it is down |
| Book and chapter summaries, tags | any chat model behind an OpenAI-compatible endpoint; in our setup a local model behind LiteLLM | `generate-index` only, never at query time | `LITELLM_URL`, `LITELLM_MODEL`, `LITELLM_API_KEY`; output is capped at 2,048 tokens, so a reasoning model has to run with reasoning off or the thinking budget eats the answer |

Conversion tools are pinned in `tools/convert.Dockerfile`: pandoc for EPUB, marker (GPU) for PDF, poppler's `pdftotext` for the identity probe. Nothing in the service calls a hosted model API; the only outbound traffic is to the containers on the same host.

The client side is built and tested against Claude Code: Streamable HTTP with a bearer token, the `initialize` handshake of protocol revision 2025-06-18, server instructions and tool descriptions written for a Claude model that decides on its own when to call a tool. One lesson from that is baked in: without the "library before the web" rule in the instructions the model's first move on a technical question was a web search, so the instructions state the rule and `search_library`'s description repeats it. The in-process tests use the official C# SDK client, which speaks the 2026-07-28 revision without a handshake, so both styles of client are exercised. Retrieval quality is measured with these models in place (`eval`, section above): on the current shelf hybrid search with reranking answers 99 of 100 audited questions in its top three at a p95 under 300 ms on the server's GPU.

Development and the Testcontainers suites run on a Windows workstation with a consumer GPU; production runs on a Linux server with two 24 GB GPUs, TEI on one and marker sharing it when a PDF is converted. Memory use is modest: bge-m3 and the reranker together take a few gigabytes; marker needs several more while it runs.

## Deploying to the server

The base compose file is the server stack. Everything host-specific is in `deploy/.env`: `LIBRARY_DATA_ROOT` and `TEI_MODELS` for the two directories, `TEI_GPU` as a UUID from `nvidia-smi -L`, `BIND_ADDRESS` for the interface the MCP server and TEI listen on, and `PG_BIND_ADDRESS`, which stays on loopback unless a workstation runs the evaluation against the server. A fresh server starts from a backup rather than from re-indexing:

```bash
git clone https://github.com/mtomorowicz/mcp-library && cd mcp-library
cp deploy/.env.example deploy/.env && $EDITOR deploy/.env
scripts/build-images.sh                  # conversion base image once (about 14 GB), then the application images
scripts/stack.sh up postgres
docker cp library-<stamp>.dump mcp-library-postgres-1:/tmp/ && docker exec -e PGPASSWORD=<PG_PASSWORD> mcp-library-postgres-1 pg_restore -U library -d library --no-owner /tmp/library-<stamp>.dump
scripts/stack.sh up
```

The migration runner sees the restored `schemaversions` table and applies nothing. Clients then point at `http://<server>:8321/mcp`. Later updates are `git pull`, `scripts/build-images.sh` and `scripts/stack.sh up`.

## Adding books to a running server

Copy the files into `<data root>/raw` on the server and run the four steps through the ingest profile. Each is incremental, so the same commands serve a single new book or a batch of fifty:

```bash
tar czf - -C /path/to/new-books . | ssh <server> 'tar xzf - -C <data root>/raw'
scripts/add-books.sh --dry-run           # on the server: what convert would do with raw/
scripts/add-books.sh                     # convert, index, generate-index (when LITELLM_URL is set), status
scripts/add-books.sh /path/to/new-books  # the same, after copying the EPUBs and PDFs in that folder into raw/
```

`add-books` runs the four steps in order; each is also available on its own through `scripts/ingest.sh`. `convert` skips books it has already done and lists failures with their reason, `index` embeds only new or changed text, `generate-index` summarises only new chapters, and `status` should end with no missing chapters. The MCP server picks the new books up on its own.

A book that should not be on the shelf goes with `remove <slug>`, which drops it from the index; `--files` also deletes its Markdown folder. Delete or replace the source file in `raw/` as well, or the next `convert` brings it back. Duplicates are caught at `convert` time (see Converting books); a PDF that an EPUB replaced keeps its slug, so nothing needs removing.

## Operations

**Backups.** The `backup` service dumps the database every night at `BACKUP_HOUR` UTC with `pg_dump --format custom` to `<data root>/backups/library-<utc timestamp>.dump` and deletes dumps older than `BACKUP_KEEP_DAYS` (14). The raw and Markdown trees are plain files and belong in the host backup; `<data root>/raw-pdf/`, when present, holds PDF copies of books the shelf has as EPUBs, kept only as a regression check for the duplicate probe (`convert --dry-run <data root>/raw-pdf` must report every file as a duplicate), and needs no backup. A `README.md` in the data root names what each folder is for. To dump right now, or before a risky change:

```bash
scripts/backup.sh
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
scripts/stack.sh up tei-embed              # recreates it with the new model
scripts/ingest.sh reindex --reason model
scripts/stack.sh restart library-mcp
```

The schema column is `halfvec(1024)`, so the new model must produce 1024 dimensions; the hosts refuse to start otherwise. Search results are wrong between the first and second step, so do it in a quiet moment.

**Metrics and dashboard.** Add `deploy/docker-compose.observability.yml` to start an OpenTelemetry collector, Prometheus (90 days) and Grafana on port 3000 (user `admin`, password `GRAFANA_ADMIN_PASSWORD`). The `mcp-library` dashboard is provisioned from `deploy/grafana/dashboards/library.json`: search latency p50/p95 by mode, rerank latency, chunks per book, queries in the last 24 hours and per hour. Without that file `library-mcp` exports nothing.

```bash
# add docker-compose.observability.yml to COMPOSE_OVERRIDES in deploy/.env, then
scripts/stack.sh up
```

On a host that already has Prometheus and Grafana, use `deploy/docker-compose.metrics-export.yml` instead: it adds only the collector and publishes the scrape endpoint on `METRICS_BIND_ADDRESS:8889`. Add a scrape job for it and copy `deploy/grafana/dashboards/library.json` into that Grafana's provisioned dashboard folder; the dashboard chooses its Prometheus datasource through a template variable, so the datasource uid does not matter.

**Retrieval evaluation from a workstation.** `eval` (or the `Eval` test category) runs against whichever stack the environment points at, so a workstation can score the server (`PG_BIND_ADDRESS` must then be the LAN interface):

```bash
PG_CONNECTION="Host=<server>;Port=5433;Database=library;Username=library;Password=<PG_PASSWORD>" \
Library__DataRoot=C:/data/library Models__EmbedUrl=http://<server>:8081 Models__RerankUrl=http://<server>:8082 \
dotnet test tests/Library.Infrastructure.Tests -c Release --filter "Category=Eval"
```

The evaluation set under `<data root>/eval/queries.json` has to exist on the machine running the test; the report lands next to it.

**Full rebuild.** `reindex --reason chunker` drops every chunk and rebuilds from `md/` unattended; afterwards `status` must show no missing chapters and `generate-index` reports every chapter as cached, because the chapter text did not change.

## License

See [`LICENSE`](LICENSE).
