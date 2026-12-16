# The MCP server

When you need this: you are connecting a client, wondering why the model did or did not use the library, or reading the usage log.

## Endpoint

`library-mcp` serves MCP Streamable HTTP at `/mcp` on port 8321. Every request must carry `Authorization: Bearer <LIBRARY_TOKEN>` from `deploy/.env`. `GET /healthz` is open and reports Postgres and both TEI servers.

```bash
scripts/stack.sh up library-mcp
scripts/health.sh                 # or scripts/health.sh <server> from another machine
```

## Tools and resources

| Tool | Arguments | Returns |
|---|---|---|
| `search_library` | `query`, `topK` (1–20, default 8), `books` (slugs), `mode` (`hybrid`, `dense`, `lexical`) | ranked hits with book, chapter, heading path, chunk ordinal, score and excerpt, at most `Search:MaxHitsPerBook` (3) per book unless `books` names one book; `booksMatched` lists every book that had a candidate with its best score and hit count |
| `read_section` | `book`, `chapter`, optional `fromChunk`/`toChunk` or `headingPath`, `maxTokens` (default 6,000, max 30,000) | the chapter Markdown, or the requested slice, with `truncatedAtChunk` when cut |
| `get_toc` | `book` | chapters with ordinal, title, tokens and chunk count |
| `list_books` | optional `query` substring, optional `tag` | slug, title, authors, year, tags, summary, chapter count, indexed time |

Resources: `library://index` is the shelf in one line per book; `library://index/{slug}` is one book with its chapters. Both serve the files `generate-index` writes.

Notes:

- Arguments are camelCase. Results are structured JSON; `read_section` carries the chapter Markdown with a `<!-- chunk N · heading path -->` comment per chunk.
- Errors the model can act on come back as readable tool errors: an unknown slug lists the three nearest, an unknown chapter gives the valid range, an embedding-server outage says to retry in lexical mode.
- Reranking is best effort; if the reranker is down the fused order is returned.

## Registering a client

```bash
scripts/register-claude.sh <server>          # runs: claude mcp add --transport http library http://<server>:8321/mcp --header "Authorization: Bearer <LIBRARY_TOKEN>"
scripts/register-claude.sh --print <server>  # only prints the command, token masked
```

The script takes the token from `deploy/.env` and the host from `BIND_ADDRESS` or the argument.

## Server instructions

The instructions sent to the client on every session describe the shelf by tag group, for example "AI (52 books): agents, rag, ..." and "Software (5 books): csharp, algorithms, ...", and state the rule: for conceptual questions on these subjects call `search_library` first; for current facts, versions and news use the web. They give the search-then-read pattern and the citation form (`Title, ch. N › heading`), and point at the two resources.

- They never list titles or per-tag counts, so they stay under 300 tokens however large the shelf grows; a test enforces it.
- They are re-read from the database at most once a minute, so a newly indexed or tagged book shows up without a restart.
- If a client ignores server instructions, put the same rule in its own prompt or `CLAUDE.md`: "For conceptual questions about <your topics>, call the library's `search_library` before searching the web; use the web for current facts, versions and news."

## How the client side was built and tested

The server is built and tested against Claude Code: Streamable HTTP with a bearer token, the `initialize` handshake of protocol revision 2025-06-18, and instructions and tool descriptions written for a model that decides on its own when to call a tool.

- One lesson is baked in: without the rule in the instructions, the model's first move on a technical question was a web search. The instructions state it and `search_library`'s description repeats it.
- The in-process tests use the official C# SDK client, which speaks the 2026-07-28 revision without a handshake, so both styles of client are exercised.

## The usage log

Every tool call and every initialize handshake is recorded in the `tool_call` table: time, client key, tool, arguments, result size, the books a search matched with their best score, latency, and the MCP protocol revision the call was made under.

- The protocol revision comes from the request's `_meta` on 2026-07-28 clients, from the `MCP-Protocol-Version` header on older clients after their handshake, and failing both from the revision the session named at initialize.
- The transport is stateless, so a session is approximated as the calls from one client address and user agent between two initialize handshakes. Clients on the 2026-07-28 revision open no handshake, so their calls count but never start a session.

```bash
scripts/ingest.sh usage --since 2026-12-01
```

The report prints calls per tool per day, calls per protocol version, the top queries, the share of searches followed by a `read_section` within ten minutes in the same session, and the share of sessions that never called a tool. `usage --candidates` drafts evaluation queries from the log; see [evaluation.md](evaluation.md).

## Telemetry

Traces and metrics are exported over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. The `Library` meter records the `library.search.duration` and `library.rerank.duration` histograms and the `library.chunks` (per book) and `library.books` gauges. Dashboards are described in [operations.md](operations.md).
