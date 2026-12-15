# mcp-library

A .NET 10 service that ingests a personal collection of technical books (EPUB and PDF), stores them as section-level chunks with embeddings in PostgreSQL + pgvector, and exposes hybrid search and full-section reading to agents over MCP (Streamable HTTP).

- Design: [`mcp-library — design plan.md`](<mcp-library — design plan.md>)
- Build order and status: [`EXECUTION-PLAN.md`](EXECUTION-PLAN.md)
- Conventions for coding sessions: [`CLAUDE.md`](CLAUDE.md)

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

Book content never enters this repository.
