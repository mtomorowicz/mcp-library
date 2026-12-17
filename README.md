# mcp-library

A .NET 10 service that turns a personal collection of technical books (EPUB and PDF) into a searchable library for AI agents. Books are converted to chapter Markdown, cut into section-level chunks, embedded and stored in PostgreSQL with pgvector, and served over MCP (Streamable HTTP) with hybrid search, reranking and full-section reading.

It runs on your own hardware: the embedding and reranking models run on a local GPU, summaries come from a local chat model, and nothing calls a hosted model API.

## Quick start

1. Configure: `cp deploy/example.env deploy/.env`, then set `PG_PASSWORD`, `LIBRARY_TOKEN`, `LIBRARY_VERSION=dev` and add `docker-compose.dev.yml` to the end of `COMPOSE_FILE`, which builds the images from the checkout. On a workstation also set `TEI_GPU_UUID` and `LIBRARY_DATA_ROOT`, and put `docker-compose.local.yml` before the development file.
2. Build the images: `scripts/build-images.sh`. The first run also builds the conversion base image, about 1.7 GB, once.
3. Start the stack: `scripts/stack.sh up`, then `scripts/stack.sh status`.
4. Add books: copy EPUB or PDF files into `<data root>/raw` and run `scripts/add-books.sh`.
5. Connect a client: `scripts/register-claude.sh <server>` registers the library in Claude Code.

`dotnet test` runs the suites. The Testcontainers suites need Docker, the `Converter` category needs `pandoc` and `pdftotext` on `PATH`, and the `Eval` category needs the running stack and an indexed shelf and skips otherwise.

## Scripts

Every script exists as `scripts/*.sh` (bash) and `scripts/*.ps1` (PowerShell) with the same arguments. They wrap `docker compose` with the files named in `COMPOSE_FILE` from `deploy/.env`, so one command line serves a workstation and the server.

| Script | Purpose |
|---|---|
| `stack up\|down\|restart\|status\|logs [service]` | the compose stack |
| `ingest <command>` | one ingest CLI command in the container: `add`, `convert`, `index`, `status`, `search`, `eval`, `generate-index`, `usage`, `remove`, `reindex` |
| `add-books [--dry-run] [paths]` | copy books into `raw/`, then convert, index, summarise, status |
| `build-images [--with-convert]` | build the application images; the conversion base image is built when missing, or rebuilt with the flag after a tool bump |
| `backup` | dump the database now |
| `health [host]` | ask the MCP server's health endpoint |
| `register-claude [--print] [host]` | register the library in Claude Code with the token from `deploy/.env` |
| `eval-remote <server>` | run the retrieval evaluation from a workstation against a server |

## What the server offers

| Tool or resource | For |
|---|---|
| `search_library` | ranked passages for a question, with book, chapter, heading path and excerpt |
| `read_section` | the Markdown of a chapter, or a slice of it around a hit |
| `get_toc` | a book's chapters with ordinal, title and size |
| `list_books` | the shelf, filtered by a text or a tag |
| `library://index` | the shelf in one line per book: title, authors, year, slug, tags, summary |
| `library://index/{slug}` | one book: summary, description, chapters with one-line summaries |

Every request carries `Authorization: Bearer <LIBRARY_TOKEN>`; `GET /healthz` is open. Details in [docs/mcp-server.md](docs/mcp-server.md).

## Models

| Role | Model | Served by |
|---|---|---|
| Embeddings | `BAAI/bge-m3` | Hugging Face Text Embeddings Inference on one GPU |
| Reranking | `BAAI/bge-reranker-v2-m3` | TEI, same GPU |
| Summaries and tags | any chat model behind an OpenAI-compatible endpoint, normally LiteLLM in front of a local model | `generate-index` only |

Conversion uses pandoc for EPUB, marker for PDF (ONNX models on the CPU) and poppler's `pdftotext` for identity. On the current shelf, hybrid search with reranking answers 99 % of the audited questions in its top three at a p95 under 300 ms. How the models are configured and swapped is in [docs/operations.md](docs/operations.md); how the client side was built and tested is in [docs/mcp-server.md](docs/mcp-server.md).

## Documentation

- [Adding books](docs/adding-books.md): conversion, duplicates, files that need metadata, removing a book.
- [Indexing and search](docs/indexing-and-search.md): chunking, embedding, the search pipeline, the status report.
- [Evaluation](docs/evaluation.md): the query set, the gate, the report, drafting queries from usage.
- [Summaries and tags](docs/summaries-and-tags.md): the two-level index, the summary cache, the tag vocabulary.
- [MCP server](docs/mcp-server.md): tools, server instructions, registering a client, the usage log.
- [Operations](docs/operations.md): deploying, backups, switching models, metrics, the data root.

## Layout

```text
src/Library.Core            domain, contracts, chunking (no I/O)
src/Library.Infrastructure  Postgres store and migrations, TEI clients, converters, Markdown parsing
src/Library.Ingest          CLI: add | convert | index | reindex | status | search | eval | generate-index | usage | remove
src/Library.Mcp             MCP server (ASP.NET Core, Streamable HTTP)
scripts/                    runner scripts, each as .sh and .ps1
docs/                       the documentation above
tests/                      unit, integration (Testcontainers) and MCP contract tests
deploy/                     compose files, backup script, collector/Prometheus/Grafana configs and the dashboard
tools/                      conversion base image (pandoc + marker + pdftotext)
```

Conventions for coding sessions are in [`CLAUDE.md`](CLAUDE.md). The design plan and execution plan are kept outside the repository. Book content never enters it.

## License

See [`LICENSE`](LICENSE).
