# Indexing and search

When you need this: you want to know what `index` stores, how a search is answered, or what `status` reports.

## Indexing

`index` cuts every converted chapter into section-level chunks, embeds them with bge-m3 through TEI and upserts them into Postgres.

- Chunks target 600 tokens and never exceed 1,000. A chunk never splits a code block, table or displayed formula, unless that block alone is over the maximum, in which case it is cut by lines and fenced again. A long listing is cut at a blank line, or in front of a line that starts in the first column, so a definition stays with its body; one line longer than the maximum stays whole.
- A new release that changes how chunks are cut says so in its upgrade note; `index` then rebuilds every book whose chunks were made the old way.
- Chunks are addressed by book, chapter and position and compared by content hash, so a re-run embeds only text that changed. Text that only moved inside its book, as when `resplit` finds a chapter start and every later chapter gets a new address, keeps the vector it had: the `reused` column counts those chunks, `embedded` the ones sent to the model.
- `reindex --reason chunker|model` drops everything and rebuilds from `md/`. Use `model` after an embedding-model switch; it also re-embeds the stored book summaries so they live in the same vector space as the chunks.

```bash
docker compose run --rm library-ingest index
docker compose run --rm library-ingest index --book <slug>
docker compose run --rm library-ingest reindex --reason chunker
```

## Search

`search` and [the web UI's Search page](web-ui.md#search) run the same retrieval `search_library` uses:

1. The query is embedded.
2. One SQL round trip returns the 50 nearest chunks by cosine distance (HNSW) and the 50 best full-text matches (`websearch_to_tsquery`, so quotes, `-term` and `OR` work; a minus is an exclusion only at the start of a word of two letters or more or of a quoted phrase, not after a bracket or inside one (`Len(s)-1`, `(-deadlock)`), a query made of exclusions alone searches for those words, a letter that stands alone in notation such as `x'`, `P(x)` or `[]<>P` is left out, beside an operator a lone digit too, a word written with a sign inside it (`k-means`, `A/B`, `I/O`, `v1.2.3`) is looked up as that word, a quoted phrase of several words goes as it is written, and only the first 40 words of the first 8,000 characters count, `a,b,c` being three; the query is parsed with the text-search configuration of each language on the shelf and a chunk is matched in its own; chunks matching every term come first, then partial matches).
3. The two lists are fused by reciprocal rank fusion.
4. The top 20 go through the bge-reranker-v2-m3 cross-encoder.
5. The best `--top` hits come back with an excerpt.

```bash
docker compose run --rm library-ingest search "how does reciprocal rank fusion combine result lists" --book my-book --top 5
docker compose run --rm library-ingest search "..." --mode dense        # or lexical; --no-rerank isolates one channel
```

Reranking is best effort: when the reranker is down, the fused order is returned.

## Status

`status` shows, per book, what has been converted and what the index holds: format, language, chapters, chunks, missing chapters, chunker version and embedding model. It ends with the size of the shelf file `index/INDEX.md` in tokens; the file stays complete, and the plan is to revisit that past 8,000 tokens.

```bash
docker compose run --rm library-ingest status
```
