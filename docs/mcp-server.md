# The MCP server

When you need this: you are connecting a client, wondering why the model did or did not use the library, or reading the usage log.

## Endpoint

`library-mcp` serves MCP Streamable HTTP at `/mcp` on port 8321. Every request must carry `Authorization: Bearer <LIBRARY_TOKEN>` from `.env`. `GET /healthz` is open and reports Postgres and both TEI servers. Without Postgres it answers 503; with a TEI server down it answers 200 with the status `Degraded` and names the server, because the MCP server runs without them: `read_section`, `get_toc`, `list_books`, `find_related` and `search_library` in `lexical` mode need no model, and a hybrid search without the reranker comes back with `reranked: false`. It also starts without them and checks the embedding model against the index as soon as the embedding server answers; a model of another dimension stops it then, as it does at start-up. With [the proxy](operations.md#one-address-without-a-port) the endpoint is also at `http://<server>/mcp`.

```bash
docker compose up -d library-mcp
curl -sS http://<server>:8321/healthz
docker compose logs library-mcp         # when it does not answer
```

## Tools and resources

| Tool | Arguments | Returns |
|---|---|---|
| `search_library` | `query`, `topK` (1–20, default 8), `books` (slugs), `tag`, `mode` (`hybrid`, `dense`, `lexical`) | ranked hits with book, chapter, heading path, chunk ordinal, score, excerpt, citation and `url`, at most `Search:MaxHitsPerBook` (3) per book unless `books` names one book; `booksMatched` lists every book that had a candidate with its best score and hit count; `reranked` and `confidence` say how far to trust the answer |
| `read_section` | `book`, `chapter`, optional `fromChunk`/`toChunk` or `headingPath`, `maxTokens` (default 6,000, max 30,000) | the chapter Markdown, or the requested slice, with `truncatedAtChunk` when cut; `skip: true` for a chapter that is kept out of search |
| `find_related` | `book`, `chapter`, `chunk` (of a search hit), `topK` (1–20, default 5), `sameBook` (default false) | the passages nearest in meaning to that passage, from other books unless `sameBook`, at most `Search:MaxHitsPerBook` (3) per book, with the cosine similarity as score and the same fields as a search hit |
| `get_toc` | `book` | chapters with ordinal, the book's own chapter number where it has one, title, tokens, chunk count and the one-line `summary` that `generate-index` wrote (null without one) |
| `list_books` | optional `query` substring, optional `tag` | slug, title, authors, year, tags, summary, chapter count, indexed time |

Resources: `library://index` is the shelf in one line per book; `library://index/{slug}` is one book with its chapters. Both serve the files `generate-index` writes. The shelf is checked against the database each time it is read: a book indexed since the file was written is listed without waiting for a summary, and a removed one is not.

Notes:

- `chapter` in a hit and `ordinal` in `get_toc` are the chapter's address, which `read_section` takes. It is the book's chapter number for most chapters, not for all: an appendix has no number, and a chapter without one pushes the later ones up. A hit's `citation` names the chapter the way the book does: `Title, ch. 6 › heading`, or `Title, Appendix A Setup › heading` where the book gives no number.
- A chapter marked `skip` in `get_toc` (front matter, references, index) is never a search hit, and `read_section` reads it all the same: its file is cut into chunks for the answer, so `fromChunk`, `toChunk`, `headingPath` and `truncatedAtChunk` work as for any chapter.
- `find_related` answers "what do the other books say about this". It compares the stored vector of the passage with the others, so it asks no model server and works while they are down.
- Arguments are camelCase. Results are structured JSON; `read_section` carries the chapter Markdown with a `<!-- chunk N · heading path -->` comment per chunk.
- `tag` keeps a search to the books carrying that subject tag; with `books` it is the books that are in both. Hits are not capped per book when one book is left.
- Errors the model can act on come back as readable tool errors: an unknown slug lists the three nearest, a tag no book carries lists the tags in use, an unknown chapter gives the valid range, an embedding-server outage says to retry in lexical mode.
- Reranking is best effort; if the reranker is down the fused order is returned and the answer says `reranked: false`. Scores of such an answer are not comparable with rerank scores.
- `confidence` is `high`, `medium` or `low`, from the best rerank score: `high` from `Search:ConfidentScore` (0.75), `low` below `Search:WeakScore` (0.3), and null when the answer is not reranked or empty. `low` means the shelf probably does not cover the question, and the tool description tells the agent to say so or look elsewhere. The two numbers were measured with `bge-reranker-v2-m3`; another reranker needs its own.
- The excerpt of a hit is the part of the passage where the words of the query stand closest together, at most `Search:ExcerptChars` (1,200) characters; it begins with `…` when it is not the start of the passage, and a code block or a displayed formula it begins inside is opened again.
- `url` opens the passage in [the web UI](web-ui.md). It is there when `WEB_URL` in `.env` names the address people reach the web UI at, such as `http://<server>:8322`; without it hits carry `url: null`.

## Registering a client

### Claude Code

```bash
claude mcp add --transport http library http://<server>:8321/mcp --header "Authorization: Bearer <LIBRARY_TOKEN>"
```

`--scope user` registers it for every project instead of the current one.

### GitHub Copilot

VS Code's Copilot sessions and the Copilot CLI read the same personal files in `~/.copilot` (`%USERPROFILE%\.copilot` on Windows), so this covers both, in every project on the machine and with nothing added to a repository.

1. **Save the token** as an environment variable, so that it is not in the settings file. On Windows, in PowerShell:

   ```powershell
   [Environment]::SetEnvironmentVariable("LIBRARY_TOKEN", "<LIBRARY_TOKEN>", "User")
   ```

   On Linux and macOS, add `export LIBRARY_TOKEN="<LIBRARY_TOKEN>"` to your shell profile.

2. **Add the server.** Keep the single quotes: Copilot fills in the variable itself.

   ```
   copilot mcp add --transport http library http://<server>:8321/mcp --header 'Authorization: Bearer ${LIBRARY_TOKEN}'
   ```

   Without the CLI, put the same entry in `~/.copilot/mcp-config.json`:

   ```json
   {
     "mcpServers": {
       "library": {
         "type": "http",
         "url": "http://<server>:8321/mcp",
         "headers": { "Authorization": "Bearer ${LIBRARY_TOKEN}" },
         "tools": ["*"]
       }
     }
   }
   ```

3. **Tell Copilot when to use it.** Without this step it often searches the web even though the library is connected. Put this in `~/.copilot/copilot-instructions.md`, which applies to every project:

   ```markdown
   For conceptual questions about software, AI, data or engineering topics, call `search_library` from the `library` MCP server before any web search or answer from memory, and cite the book and chapter. Use the web for current facts, versions and news, or when the library has nothing relevant.
   ```

   Change the topics to what is on your shelf.

Then close every VS Code window, open it again so that it sees the variable, and start a new chat with **Copilot** as the session target. Ask something your books cover: a `search_library` call should appear above the answer.

- **It searches the web instead:** start the question with "Use the library MCP server". If that works, the connection is fine and step 3 is missing.
- **The server is missing or fails to connect:** run `Chat: Open Customizations` from the Command Palette and look under **MCP Servers**. A 401 means VS Code does not see the token; close all its windows and open it again.
- **One project only:** put the same `mcpServers` entry in a `.mcp.json` file in that project's folder instead of step 2, and the text of step 3 in its `.github/copilot-instructions.md`. Copilot loads `.mcp.json` only from a folder you have marked as trusted; the CLI asks when you first start it there.
- **`${input:...}` prompts** from VS Code's own `mcp.json` format do not work in Copilot sessions; use the environment variable.
- **Privacy:** the passages Copilot finds are sent to the Copilot service, under whichever account you are signed in with.

## Server instructions

The instructions sent to the client on every session describe the shelf by tag group, for example "AI (52 books): agents, rag, ..." and "Software (5 books): csharp, algorithms, ...", and state the rule: for conceptual questions on these subjects call `search_library` first; for current facts, versions and news use the web. They give the search-then-read pattern, tell the agent to cite with the hit's `citation`, name `find_related` for what other books say about a hit, and point at the two resources.

- They never list titles or per-tag counts, so they stay under 300 tokens however large the shelf grows; a test enforces it.
- They are re-read from the database at most once a minute, so a newly indexed or tagged book shows up without a restart.
- If a client ignores server instructions, put the same rule in its own prompt, `CLAUDE.md` or, for Copilot, the [personal instructions file](#github-copilot): "For conceptual questions about <your topics>, call the library's `search_library` before searching the web; use the web for current facts, versions and news."

## How the client side was built and tested

The server is built against Claude Code and also tested with GitHub Copilot (CLI and VS Code): Streamable HTTP with a bearer token, the `initialize` handshake of protocol revision 2025-06-18, and instructions and tool descriptions written for a model that decides on its own when to call a tool.

- One lesson is baked in: without the rule in the instructions, the model's first move on a technical question was a web search. The instructions state it and `search_library`'s description repeats it.
- The in-process tests use the official C# SDK client, which speaks the 2026-07-28 revision without a handshake, so both styles of client are exercised.

## The usage log

Every tool call and every initialize handshake is recorded in the `tool_call` table: time, client key, tool, arguments, result size, the books a search matched with their best score, latency, and the MCP protocol revision the call was made under.

- The protocol revision comes from the request's `_meta` on 2026-07-28 clients, from the `MCP-Protocol-Version` header on older clients after their handshake, and failing both from the revision the session named at initialize.
- The transport is stateless, so a session is approximated as the calls from one client address and user agent between two initialize handshakes. Clients on the 2026-07-28 revision open no handshake, so their calls count but never start a session.

```bash
docker compose run --rm library-ingest usage --since 2026-12-01
```

The report prints calls per tool per day, calls per protocol version, the top queries, the share of searches followed by a `read_section` within ten minutes in the same session, and the share of sessions that never called a tool. Searches and chapters opened in [the web UI](web-ui.md) are logged as well, under the client name `library-web`; the report names them on a line of their own, and `--include-ui` counts them with the agents' calls. `usage --candidates` drafts evaluation queries from the log; see [evaluation.md](evaluation.md).

## Telemetry

Traces and metrics are exported over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. The `Library` meter records the `library.search.duration` and `library.rerank.duration` histograms and the `library.chunks` (per book) and `library.books` gauges. Dashboards are described in [operations.md](operations.md).
