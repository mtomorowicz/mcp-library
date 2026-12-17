# Operations

When you need this: a fresh server, a backup or restore, a model switch, metrics, or a question about what sits in the data root.

Commands on this page run in the folder with the compose files: the folder you unpacked a release into, or `deploy/` in a checkout. Installing and upgrading are in the [README](../README.md#install).

## Settings

Everything specific to a machine is in `.env`, next to the compose files:

| Setting | Meaning |
|---|---|
| `LIBRARY_DATA_ROOT`, `TEI_MODELS` | the data root and the model cache on the host |
| `TEI_GPU` | the GPU as a UUID from `nvidia-smi -L`; with `docker-compose.local.yml` it is `TEI_GPU_UUID` |
| `BIND_ADDRESS` | the interface the MCP server and TEI listen on |
| `PG_BIND_ADDRESS` | loopback unless a workstation runs the evaluation against the server |
| `COMPOSE_FILE` | the compose files of this stack, comma separated: `docker-compose.yml`, then `docker-compose.local.yml` on a workstation, `docker-compose.metrics-export.yml` or `docker-compose.observability.yml` for metrics, `docker-compose.dev.yml` in a checkout to build the images from source, and last any file of your own |
| `LIBRARY_VERSION` | only in a checkout: the tag of the application images, `dev`. A release names its version in the compose files |
| `EMBED_MODEL`, `Conversion__Parallelism`, `INDRA_THREADS`, `LITELLM_*` | model and ingest settings, see below; `INDRA_THREADS` is the onnxruntime thread count for marker's OCR models (16 measured best on 64 cores, 4 is marker's own default, 64 is slower) |

`docker-compose.local.yml` is for a Windows or Linux workstation with Docker Desktop: named volumes instead of bind mounts and the GPU picked by UUID. There the database lives in a Docker volume, so `docker compose down -v` deletes it, and it can delete the downloaded models too.

Every long-running service has the `unless-stopped` restart policy, so with Docker enabled at boot the stack comes back after a reboot on its own. A service stopped by hand stays down until started again, and after `docker compose down` only `docker compose up -d` brings the stack back.

### Hardware

The GPU runs the two model servers, `tei-embed` and `tei-rerank`. Measured with the models and limits of the compose file:

| | RTX 3090 | RTX 5080 | CPU only, 32 cores |
|---|---|---|---|
| GPU memory, idle | 2.8 GB | 2.9 GB | – |
| GPU memory, peak under full load | 4.5 GB | 5.1 GB | – |
| Embedding a question | 24 ms | 22 ms | 155 ms |
| Reranking 20 passages of about 500 words | 236 ms | 143 ms | 36 s |

- **GPU memory:** have about 6 GB free. A desktop and other programs on the same card need theirs on top.
- **Without a GPU** the models do run, but a reranked search takes over half a minute, so it is not a supported setup.
- **Driver:** the model server needs one that supports CUDA 12.2 or later; `nvidia-smi` shows the CUDA version.
- **RAM:** each model server takes about 2.7 GB with the 8 tokenization workers the compose file sets. Left alone it starts one per CPU thread, at about 0.25 GB each, which was no faster: 16 GB per server on a 64-thread machine, and the same time to index eight books.
- **PDFs** are converted on the CPU and need a few gigabytes of RAM more while that runs.

### Another GPU

The compose file uses the Text Embeddings Inference image for Ampere 8.6 cards, such as the RTX 3090 or the A10. Other generations have [their own image tag](https://huggingface.co/docs/text-embeddings-inference/supported_models#supported-hardware):

| GPU | Tag | |
|---|---|---|
| RTX 20 series, T4 | `turing-1.9` | experimental upstream, not tested here |
| RTX 30 series, A10, A40 | `86-1.9` | the default; runs in production |
| A100, A30 | `1.9` | not tested here |
| RTX 40 series | `89-1.9` | not tested here |
| RTX 50 series | `120-1.9` | experimental upstream; tested on an RTX 5080 |
| GTX 10 series, V100 and older | – | not supported |

Put the tag in a file of your own, for example `docker-compose.mine.yml`, and add that file to the end of `COMPOSE_FILE`:

```yaml
services:
  tei-embed:
    image: ghcr.io/huggingface/text-embeddings-inference:<tag for your GPU>
  tei-rerank:
    image: ghcr.io/huggingface/text-embeddings-inference:<tag for your GPU>
```

### Moving to a new machine

Install the release there, but do not start it yet. Copy `raw/`, `md/`, `index/` and `eval/` from the old data root and the latest dump into `backups/`, then restore the dump into the empty database and start the rest:

```bash
docker compose run --rm --entrypoint pg_restore backup -h postgres -U library -d library --no-owner /backups/library-<stamp>.dump
docker compose up -d
```

## Models

| Role | Model | Served by | Setting |
|---|---|---|---|
| Embeddings | `BAAI/bge-m3`, 1,024 dimensions stored as `halfvec`, 8,192-token input window | Hugging Face Text Embeddings Inference (`tei-embed`) on one GPU, pinned by UUID | `EMBED_MODEL` / `Models__EmbedModel`; a change means `reindex --reason model`, and start-up refuses a `Chunking:MaxTokens` larger than the model's window |
| Reranking | `BAAI/bge-reranker-v2-m3` | TEI (`tei-rerank`), same GPU | `Models__RerankUrl`; best effort |
| Summaries and tags | any chat model behind an OpenAI-compatible endpoint | `generate-index` only, never at query time | `LITELLM_URL`, `LITELLM_MODEL`, `LITELLM_API_KEY` |

Conversion tools are pinned in `tools/convert.Dockerfile`: pandoc for EPUB, marker for PDF, poppler's `pdftotext` for the identity probe; the Python packages around marker are locked with hashes in `tools/convert.requirements.txt`. marker 2.x runs its layout and OCR models through onnxruntime on the CPU and never loads torch, so the image carries no CUDA libraries; the GPU is for the two TEI servers only. Nothing in the service calls a hosted model API; the only outbound traffic is to the containers on the same host.

Development and the Testcontainers suites run on a Windows workstation with a consumer GPU; production runs on a Linux server with two 24 GB GPUs, TEI on one. bge-m3 and the reranker together take a few gigabytes of GPU memory; marker uses CPU cores and a few gigabytes of RAM while a PDF converts.

### Switching the embedding model

`EMBED_MODEL` in `.env` drives both the TEI container and the model name recorded on every book:

```bash
docker compose up -d                                            # recreates tei-embed and library-mcp with the new model
docker compose run --rm library-ingest reindex --reason model   # rebuilds every vector, including the book summaries
```

The schema column is `halfvec(1024)`, so the new model must produce 1,024 dimensions; the hosts refuse to start otherwise. Search results are wrong between the first and second step, so do it in a quiet moment.

## Backups

The `backup` service dumps the database every night at `BACKUP_HOUR` UTC with `pg_dump --format custom` to `<data root>/backups/library-<utc timestamp>.dump` and deletes dumps older than `BACKUP_KEEP_DAYS` (14). When the machine was off at that hour, the dump is made as soon as the service starts again. A failed dump leaves no file and deletes nothing; `docker compose logs backup` shows it.

```bash
docker compose run --rm backup once    # dump right now, or before a risky change
```

Restore drill: restore into a scratch database first, compare counts with the live one, then swap only if they agree.

```bash
docker compose run --rm --entrypoint createdb backup -h postgres -U library library_restore
docker compose run --rm --entrypoint pg_restore backup -h postgres -U library -d library_restore --no-owner /backups/library-<stamp>.dump
docker compose run --rm --entrypoint psql backup -h postgres -U library -d library_restore -c "select count(*) books from book" -c "select count(*) chunks from chunk"
docker compose run --rm --entrypoint dropdb backup -h postgres -U library library_restore
```

A lost database can also be rebuilt from `md/` with `reindex --reason chunker`; for a shelf of this size that takes minutes, not hours. Afterwards `status` must show no missing chapters and `generate-index` reports every chapter as cached, because the chapter text did not change.

## The data root

`LIBRARY_DATA_ROOT` on the host is `/data/library` inside the containers; paths stored in the database are relative to it. The service creates the folders it needs; a short `README.md` in the data root saying what each folder is for and which ones are backed up is worth keeping by hand, since the folder is outside the repository.

| Folder | What | Backup |
|---|---|---|
| `raw/` | source EPUB and PDF files | host backup |
| `md/` | one folder per book slug: chapter Markdown, `assets/`, `book.json` | host backup |
| `index/` | `INDEX.md`, `books/<slug>.md`, `cache/` of model summaries | host backup |
| `db/` | the Postgres data directory | through `backups/` |
| `backups/` | nightly dumps | host backup |
| `eval/` | `queries.json`, `reports/`, `candidates-<date>.md` | host backup |
| `raw-pdf/` | PDF copies of books held as EPUBs; a regression check for the duplicate probe only, never converted | none |

## Metrics and dashboards

Add `docker-compose.observability.yml` to `COMPOSE_FILE` to start an OpenTelemetry collector, Prometheus (90 days) and Grafana on port 3000 (user `admin`, password `GRAFANA_ADMIN_PASSWORD`), then run `docker compose up -d`. The `mcp-library` dashboard is provisioned from `grafana/dashboards/library.json`: search latency p50/p95 by mode, rerank latency, chunks per book, queries in the last 24 hours and per hour. Without an override `library-mcp` exports nothing.

On a host that already has Prometheus and Grafana, use `docker-compose.metrics-export.yml` instead: it adds only the collector and publishes the scrape endpoint on `METRICS_BIND_ADDRESS:8889`. Add a scrape job for it and copy `grafana/dashboards/library.json` into that Grafana's provisioned dashboard folder; the dashboard chooses its Prometheus datasource through a template variable, so the datasource uid does not matter.

## Evaluation from a workstation

`eval` can measure a server's stack from a workstation that has the compose files too. `--no-deps` keeps the local stack down, and the query set comes from `eval/queries.json` in the local data root. On the server, `PG_BIND_ADDRESS` must be the LAN interface:

```bash
docker compose run --rm --no-deps -e PG_CONNECTION="Host=<server>;Port=5433;Database=library;Username=library;Password=<PG_PASSWORD>" -e Models__EmbedUrl=http://<server>:8081 -e Models__RerankUrl=http://<server>:8082 library-ingest eval
```

`eval`, `search`, `status` and `usage` never change a schema. Against a database older than the CLI they stop and name both versions; against a newer one they warn and run. Only `add`, `index`, `reindex`, `generate-index`, `remove` and the MCP server apply migrations.

The test host takes the same settings:

```bash
PG_CONNECTION="Host=<server>;Port=5433;Database=library;Username=library;Password=<PG_PASSWORD>" \
Library__DataRoot=<data root> Models__EmbedUrl=http://<server>:8081 Models__RerankUrl=http://<server>:8082 \
dotnet test tests/Library.Infrastructure.Tests -c Release --filter "Category=Eval"
```

## Publishing a release

Two kinds of tag start a workflow; nothing is published from a branch, and a published image tag is never moved.

| Tag | Publishes |
|---|---|
| `convert-base-v<N>` | `library-convert:v<N>`, the conversion tools, and a release with the source of pandoc and Poppler. Needed only when a tool or a package in `tools/convert.requirements.txt` changes; afterwards set the new tag as `CONVERT_IMAGE` in `src/Library.Ingest/Dockerfile` |
| `v<version>` | after the tests pass: `library-mcp` and `library-ingest` with that tag, then a release with the version's section of `CHANGELOG.md`, the deploy archive, its checksum and the image digests. A version with a dash, such as `v0.2.0-rc1`, becomes a pre-release |

Before tagging `v<version>`, write its section in [`CHANGELOG.md`](../CHANGELOG.md) under the heading `## v<version> (<date>)`. Without one the workflow stops before it publishes anything. A pre-release uses the section of its final version.

A package is private after its first push: make it public once in its settings on GitHub. If a run fails after it has pushed an image, re-run only the failed jobs, or use a new version when the failed job is the one that pushes.

The archive can be built and checked locally with `.github/scripts/build-deploy-archive.sh` and `.github/scripts/verify-deploy-archive.sh`, which needs `jq`.

`.github/workflows/actions.lock` holds the commit of every GitHub action the workflows use. After changing a `uses:` line, run `gh actions-lock` and commit the result; CI fails when the file is out of date.
