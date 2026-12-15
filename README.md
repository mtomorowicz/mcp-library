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
