# Summaries and tags

When you need this: the shelf file or a book page looks wrong, a book has no tags, or you want to change the vocabulary.

## The two-level index

`generate-index` writes under the data root:

- `index/INDEX.md`: one line per book with slug, subject tags and a short summary; title, authors and year stand in until a book has a summary. Served as `library://index`, which adds any book indexed since the file was written.
- `index/books/<slug>.md`: the book's summary, the publisher's description when the EPUB has one, and every chapter with a one-line summary. Served as `library://index/{slug}`.

The book summary and tags are also stored in the database with an embedding, so `list_books` can filter by tag. The web UI shows the summaries on a book's page and offers the tags as subjects to filter the shelf and a search by.

```bash
# in .env
LITELLM_URL=http://litellm:4000/v1/
LITELLM_MODEL=<model name as the endpoint knows it>
LITELLM_API_KEY=<optional>

docker compose run --rm library-ingest generate-index
docker compose run --rm library-ingest generate-index --book <slug>    # one book; the other lines of the shelf file come from the database
docker compose run --rm library-ingest generate-index --force          # ask the model again for everything
```

Summaries come from any OpenAI-compatible chat endpoint, normally LiteLLM in front of a local model. Output is capped at 2,048 tokens, so a reasoning model has to run with reasoning off or the thinking budget eats the answer.

## The cache

- Each chapter summary is cached under `index/cache/<sha256 of the chapter text>.txt`.
- Each book entry is cached under `index/cache/books/<slug>.json`, keyed by the hash of its input: description, chapter titles, chapter summaries and the tag list.
- Re-running after a re-index only summarises what changed.
- A chapter the model fails on is listed without a summary, a failed book entry keeps the stored one, the command exits 1, and the next run retries only what is missing.
- A cache file that cannot be read, such as one cut short by a crash, counts as missing and is written again.

## Prompts

- The chapter prompt sends the heading outline in full and the text cut to `Summaries:MaxInputTokens` (12,000 by default).
- The book prompt sends the publisher's description (`dc:description` from the EPUB) and the chapter list.

## Tags

Tags come from a closed vocabulary in `config/tags.json` next to the binaries; `Summaries:TagsFile` points elsewhere if needed. About 40 subjects in two groups, each with a one-line description the model sees:

| Group | Tags |
|---|---|
| AI | `agents`, `rag`, `search`, `llm-fundamentals`, `prompting`, `fine-tuning`, `reasoning`, `rl`, `evaluation`, `mlops`, `ml-systems`, `deep-learning`, `classic-ai`, `causal`, `interpretability`, `security`, `governance`, `ethics-society`, `ai-strategy`, `product`, `coding`, `conversational-ai`, `enterprise-platforms`, `cloud`, `data`, `time-series`, `generative-media`, `productivity` |
| Software | `csharp`, `dotnet`, `algorithms`, `data-structures`, `testing`, `software-architecture`, `databases`, `distributed-systems`, `performance`, `concurrency`, `functional-programming`, `application-security`, `formal-methods` |

The model picks one to four tags per book; anything outside the list is dropped. The group is what the server instructions summarise the shelf by.

To change the vocabulary, edit the file and run `generate-index` again. The book entry's cache key includes the tag list, so every entry is re-tagged without `--force`, which would also redo the chapter summaries.
