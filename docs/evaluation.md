# Evaluation

When you need this: a batch of books landed, retrieval changed, or you want to turn real usage into test questions.

## The query set

`eval` scores every retrieval mode over `<data root>/eval/queries.json`. The set lives outside the repository because it names the books on your shelf. Each entry is a question with the chapters that count as an answer:

```json
[
  { "id": "q001", "query": "what is reciprocal rank fusion", "books": null,
    "accept": [ { "book": "my-book", "chapter": 10 }, { "book": "other-book", "chapter": 15 } ], "tags": ["rag"] },
  { "id": "q002", "query": "hyperautomation", "books": ["my-book"], "accept": [], "tags": ["strategy"] },
  { "id": "q003", "query": "...", "books": null, "accept": [ { "book": "my-book", "chapter": 4 } ], "tags": [],
    "source": "usage", "note": "audited: the asked-for chapter ranks sixth behind three good answers; known miss" }
]
```

| Field | Meaning |
|---|---|
| `books` | restricts the search to these slugs; `null` searches the whole shelf |
| `accept` | every chapter that counts as a hit; empty with `books` set means any chapter of those books |
| `tags` | free labels for grouping |
| `source` | `manual` (default) or `usage` for entries drafted from the usage log; the report scores the production mode per source when both are present |
| `note` | an audit finding, printed with the query and, when it misses, under "Known misses" |

## Running it

```bash
scripts/ingest.sh eval                                   # on the machine running the stack; report at <data root>/eval/reports/<date>.md
scripts/ingest.sh eval --report path.md --top 10 --all-modes
scripts/eval-remote.sh <server> --ablations              # from a workstation; needs dotnet and the server's Postgres port open
dotnet test --filter Category=Eval                       # the same gate from the test host
```

The test host and a direct `dotnet run` need the live stack through `PG_CONNECTION`, `Library__DataRoot`, `Models__EmbedUrl` and `Models__RerankUrl`; `eval-remote` sets them from `deploy/.env`. The query set has to exist on the machine running the command, and the report lands next to it.

## What it measures

Per mode (`dense`, `lexical`, `hybrid`, `hybrid+rerank`, and fusion ablations with `--ablations`):

- hit@3: an accepted chapter among the top 3 hits the agent receives
- MRR
- how often an accepted book is among the first three books
- how often the accepted chapter is among the first three chapters of its book
- p50 and p95 latency

The gate is hit@3 ≥ 85 % and p95 ≤ 400 ms on `hybrid+rerank`; everything else is diagnostic. The exit code is 1 when the gate fails.

The Markdown report lists the misses and, for every query, the top hits grouped by book with heading path, score and a tick on accepted chapters. That makes expectations re-auditable in minutes after a batch of books lands: a query whose "expected" chapter is no longer the only good answer gets more `accept` entries, not a lower score.

## Drafting queries from usage

`usage --candidates` turns the logged searches into the next evaluation set:

```bash
scripts/ingest.sh usage --candidates --since 2026-12-01 > candidates.json
```

- Every distinct logged query not in `queries.json` yet becomes a draft entry with `source: "usage"`, printed as JSON on stdout; ids continue after the highest existing one.
- A `read_section` that followed the search within ten minutes in the same session prefills `accept` with that book and chapter.
- Without one, `accept` stays empty and the note lists the books the search matched, so the draft is not valid until someone has judged it.
- A Markdown audit table goes to `<data root>/eval/candidates-<date>.md`; `--audit` chooses another path.
