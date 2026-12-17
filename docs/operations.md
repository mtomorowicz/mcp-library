# Operations

When you need this: a fresh server, a backup or restore, a model switch, metrics, or a question about what sits in the data root.

## Deploying to a server

The base compose file is the server stack. Everything host-specific is in `deploy/.env`:

| Setting | Meaning |
|---|---|
| `LIBRARY_DATA_ROOT`, `TEI_MODELS` | the data root and the model cache on the host |
| `TEI_GPU` | the GPU as a UUID from `nvidia-smi -L` |
| `BIND_ADDRESS` | the interface the MCP server and TEI listen on |
| `PG_BIND_ADDRESS` | loopback unless a workstation runs the evaluation against the server |
| `COMPOSE_FILE` | the compose files of this stack, comma separated: `docker-compose.yml`, then `docker-compose.local.yml` on a workstation, `docker-compose.metrics-export.yml` or `docker-compose.observability.yml` for metrics, and `docker-compose.dev.yml` last to build the images from a checkout |
| `LIBRARY_VERSION` | the tag of the application images; `dev` in a checkout |
| `EMBED_MODEL`, `Conversion__Parallelism`, `INDRA_THREADS`, `LITELLM_*` | model and ingest settings, see below; `INDRA_THREADS` is the onnxruntime thread count for marker's OCR models (16 measured best on 64 cores, 4 is marker's own default, 64 is slower) |

A fresh server starts from a backup rather than from re-indexing:

```bash
git clone https://github.com/mtomorowicz/mcp-library && cd mcp-library
cp deploy/example.env deploy/.env && $EDITOR deploy/.env
scripts/build-images.sh                  # builds the conversion base image when missing (about 1.7 GB), then the application images
scripts/stack.sh up postgres
docker cp library-<stamp>.dump mcp-library-postgres-1:/tmp/ && docker exec -e PGPASSWORD=<PG_PASSWORD> mcp-library-postgres-1 pg_restore -U library -d library --no-owner /tmp/library-<stamp>.dump
scripts/stack.sh up
```

The migration runner sees the restored `schemaversions` table and applies nothing. Clients then point at `http://<server>:8321/mcp`. Later updates are `git pull`, `scripts/build-images.sh` and `scripts/stack.sh up`.

Every long-running service has the `unless-stopped` restart policy, so with Docker enabled at boot the stack comes back after a reboot on its own. A service stopped by hand stays down until started again, and `scripts/stack.sh down` removes the containers, after which only `scripts/stack.sh up` brings them back.

The local override (`docker-compose.local.yml`) is for a Windows or Linux workstation with Docker Desktop: named volumes instead of bind mounts and the GPU picked by UUID.

## Models

| Role | Model | Served by | Setting |
|---|---|---|---|
| Embeddings | `BAAI/bge-m3`, 1,024 dimensions stored as `halfvec`, 8,192-token input window | Hugging Face Text Embeddings Inference (`tei-embed`) on one GPU, pinned by UUID | `EMBED_MODEL` / `Models__EmbedModel`; a change means `reindex --reason model`, and start-up refuses a `Chunking:MaxTokens` larger than the model's window |
| Reranking | `BAAI/bge-reranker-v2-m3` | TEI (`tei-rerank`), same GPU | `Models__RerankUrl`; best effort |
| Summaries and tags | any chat model behind an OpenAI-compatible endpoint | `generate-index` only, never at query time | `LITELLM_URL`, `LITELLM_MODEL`, `LITELLM_API_KEY` |

Conversion tools are pinned in `tools/convert.Dockerfile`: pandoc for EPUB, marker for PDF, poppler's `pdftotext` for the identity probe; the Python packages around marker are locked with hashes in `tools/convert.requirements.txt`. marker 2.x runs its layout and OCR models through onnxruntime on the CPU and never loads torch, so the image carries no CUDA libraries; the GPU is for the two TEI servers only. Nothing in the service calls a hosted model API; the only outbound traffic is to the containers on the same host.

Development and the Testcontainers suites run on a Windows workstation with a consumer GPU; production runs on a Linux server with two 24 GB GPUs, TEI on one. bge-m3 and the reranker together take a few gigabytes of GPU memory; marker uses CPU cores and a few gigabytes of RAM while a PDF converts.

### Switching the embedding model

`EMBED_MODEL` in `deploy/.env` drives both the TEI container and the model name recorded on every book:

```bash
scripts/stack.sh up tei-embed              # recreates it with the new model
scripts/ingest.sh reindex --reason model   # rebuilds every vector, including the book summaries
scripts/stack.sh restart library-mcp
```

The schema column is `halfvec(1024)`, so the new model must produce 1,024 dimensions; the hosts refuse to start otherwise. Search results are wrong between the first and second step, so do it in a quiet moment.

## Backups

The `backup` service dumps the database every night at `BACKUP_HOUR` UTC with `pg_dump --format custom` to `<data root>/backups/library-<utc timestamp>.dump` and deletes dumps older than `BACKUP_KEEP_DAYS` (14).

```bash
scripts/backup.sh    # dump right now, or before a risky change
```

Restore drill: restore into a scratch database first, compare counts with the live one, then swap only if they agree.

```bash
docker cp /data/library/backups/library-<stamp>.dump mcp-library-postgres-1:/tmp/restore.dump
docker exec -e PGPASSWORD=<PG_PASSWORD> mcp-library-postgres-1 sh -c '
  psql -U library -d postgres -c "CREATE DATABASE library_restore" &&
  pg_restore -U library -d library_restore --no-owner /tmp/restore.dump &&
  psql -U library -d library_restore -c "select count(*) books from book" -c "select count(*) chunks from chunk"'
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

Add `docker-compose.observability.yml` to `COMPOSE_FILE` to start an OpenTelemetry collector, Prometheus (90 days) and Grafana on port 3000 (user `admin`, password `GRAFANA_ADMIN_PASSWORD`), then `scripts/stack.sh up`. The `mcp-library` dashboard is provisioned from `deploy/grafana/dashboards/library.json`: search latency p50/p95 by mode, rerank latency, chunks per book, queries in the last 24 hours and per hour. Without an override `library-mcp` exports nothing.

On a host that already has Prometheus and Grafana, use `docker-compose.metrics-export.yml` instead: it adds only the collector and publishes the scrape endpoint on `METRICS_BIND_ADDRESS:8889`. Add a scrape job for it and copy `deploy/grafana/dashboards/library.json` into that Grafana's provisioned dashboard folder; the dashboard chooses its Prometheus datasource through a template variable, so the datasource uid does not matter.

## Evaluation from a workstation

`scripts/eval-remote.sh <server>` runs `eval` from a workstation against the server's stack, reading `PG_PASSWORD` and `LIBRARY_DATA_ROOT` from the workstation's `deploy/.env`; `PG_BIND_ADDRESS` on the server must then be the LAN interface.

Without the .NET SDK the same run works in the ingest container, from the folder with the compose files. `--no-deps` keeps the local stack down, and the query set comes from `eval/queries.json` in the local data root:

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
| `v<version>` | after the tests pass: `library-mcp` and `library-ingest` with that tag, then a release with the deploy archive, its checksum and the image digests. A version with a dash, such as `v0.2.0-rc1`, becomes a pre-release |

A package is private after its first push: make it public once in its settings on GitHub. If a run fails after it has pushed an image, re-run only the failed jobs, or use a new version when the failed job is the one that pushes.

The archive can be built and checked locally with `.github/scripts/build-deploy-archive.sh` and `.github/scripts/verify-deploy-archive.sh`, which needs `jq`.

`.github/workflows/actions.lock` holds the commit of every GitHub action the workflows use. After changing a `uses:` line, run `gh actions-lock` and commit the result; CI fails when the file is out of date.
