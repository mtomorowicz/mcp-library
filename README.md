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

`index` cuts every converted chapter into section-level chunks (600 tokens target, 1,000 maximum, never inside a code block), embeds them with bge-m3 through TEI and upserts them into Postgres. Chunks are addressed by book, chapter and position, and compared by content hash, so a re-run embeds only text that changed. `reindex --reason chunker|model` drops everything and rebuilds. `status` shows, per book, what has been converted and what the index holds.

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml --profile ingest run --rm library-ingest index
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.local.yml --profile ingest run --rm library-ingest status
```

Book content never enters this repository.
