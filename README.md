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

## Acknowledgments

This project stands on other people's work. Thank you to everyone who writes and maintains it. Each component keeps its own licence; the MIT licence of this repository covers only the code written here.

### Conversion tools, in the ingest image

| Component | Used for | Licence |
|---|---|---|
| [pandoc](https://pandoc.org) 3.14 | EPUB to Markdown | GPL-2.0-or-later |
| [Poppler](https://poppler.freedesktop.org) 22.12.0, Debian's build 22.12.0-2+deb12u3 | `pdftotext`, reading a PDF's identity | GPL-2.0 or GPL-3.0 |
| [marker](https://github.com/datalab-to/marker), [Surya](https://github.com/datalab-to/surya) and [Indra OCR](https://github.com/datalab-to/indra) by Datalab | PDF to Markdown | Apache-2.0 (code only, see the models below) |
| [ONNX Runtime](https://onnxruntime.ai) | running the OCR and layout models | MIT |
| [OpenCV](https://github.com/opencv/opencv), with [FFmpeg](https://ffmpeg.org) inside its Python package | image processing for marker | Apache-2.0; FFmpeg is LGPL-2.1 |
| [PDFium](https://pdfium.googlesource.com/pdfium/) through [pypdfium2](https://github.com/pypdfium2-team/pypdfium2) | reading PDF pages | BSD-3-Clause and Apache-2.0 |
| [Python](https://www.python.org) | running marker | PSF-2.0 |

pandoc and Poppler are separate programs that the ingest CLI starts as child processes. Their source, in exactly these versions, is attached to the release [`convert-base-v1`](https://github.com/mtomorowicz/mcp-library/releases/tag/convert-base-v1); their licence texts are in the image under `/licenses`.

### Models

No image contains model weights, except the bge-m3 tokenizer file. The rest is downloaded at first use, under the model's own licence.

| Model | Used for | Licence |
|---|---|---|
| [`BAAI/bge-m3`](https://huggingface.co/BAAI/bge-m3) | embeddings; its tokenizer file is part of this repository | MIT |
| [`BAAI/bge-reranker-v2-m3`](https://huggingface.co/BAAI/bge-reranker-v2-m3) | reranking | Apache-2.0 |
| [`datalab-to/indra-ocr`](https://huggingface.co/datalab-to/indra-ocr) | OCR and layout when marker converts a PDF | [modified OpenRAIL-M](https://huggingface.co/datalab-to/indra-ocr/blob/main/LICENSE) |

**The Datalab model licence limits commercial use.** Organisations with more than $5 million in yearly revenue or in total funding may use the weights only for research or personal use, and nobody may use them in a product that competes with Datalab. The licence also sets terms for the converted output. Read it before converting PDFs for anything but personal use; EPUB conversion does not use these models.

### Services the stack runs

These run from their publishers' own images.

| Component | Used for | Licence |
|---|---|---|
| [PostgreSQL](https://www.postgresql.org) | storage and full-text search | PostgreSQL License |
| [pgvector](https://github.com/pgvector/pgvector) | vector search | PostgreSQL License |
| [Text Embeddings Inference](https://github.com/huggingface/text-embeddings-inference) by Hugging Face | serving both bge models | Apache-2.0 |
| [OpenTelemetry Collector](https://github.com/open-telemetry/opentelemetry-collector-contrib) | metrics, optional | Apache-2.0 |
| [Prometheus](https://prometheus.io) | metrics, optional | Apache-2.0 |
| [Grafana](https://grafana.com/oss/grafana/) | dashboard, optional | AGPL-3.0 |

### .NET libraries

Both applications run on [.NET](https://github.com/dotnet/runtime) and, for the server, [ASP.NET Core](https://github.com/dotnet/aspnetcore) (MIT). The packages they use directly:

| Package | Used for | Licence |
|---|---|---|
| [ModelContextProtocol](https://github.com/modelcontextprotocol/csharp-sdk) | the MCP server | Apache-2.0 |
| [Npgsql](https://github.com/npgsql/npgsql) | PostgreSQL driver | PostgreSQL License |
| [Dapper](https://github.com/DapperLib/Dapper) | SQL mapping | Apache-2.0 |
| [pgvector-dotnet](https://github.com/pgvector/pgvector-dotnet) | vector types | MIT |
| [DbUp](https://github.com/DbUp/DbUp) | database migrations | MIT |
| [Markdig](https://github.com/xoofx/markdig) | Markdown parsing | BSD-2-Clause |
| [YamlDotNet](https://github.com/aaubry/YamlDotNet) | YAML | MIT |
| [Microsoft.ML.Tokenizers](https://github.com/dotnet/machinelearning) | token counting | MIT |
| [System.CommandLine](https://github.com/dotnet/command-line-api) | the ingest CLI | MIT |
| [Microsoft.Extensions](https://github.com/dotnet/extensions), with [Polly](https://github.com/App-vNext/Polly) for resilience | hosting, options, HTTP retries | MIT; Polly is BSD-3-Clause |
| [OpenTelemetry .NET](https://github.com/open-telemetry/opentelemetry-dotnet) | traces and metrics | Apache-2.0 |
| [AspNetCore.Diagnostics.HealthChecks](https://github.com/Xabaril/AspNetCore.Diagnostics.HealthChecks) | health endpoint | Apache-2.0 |

Development and tests also use [xUnit](https://xunit.net), [Shouldly](https://github.com/shouldly/shouldly), [Testcontainers](https://dotnet.testcontainers.org) and [Coverlet](https://github.com/coverlet-coverage/coverlet). The EPUB test fixtures are public-domain books from [Project Gutenberg](https://www.gutenberg.org).

### Full package lists

<details>
<summary>All 74 NuGet packages, direct and transitive</summary>

| Licence | Packages |
|---|---|
| MIT | `dbup-core`, `dbup-postgresql`, `Microsoft.Extensions.AI.Abstractions`, `Microsoft.Extensions.AmbientMetadata.Application`, `Microsoft.Extensions.Compliance.Abstractions`, `Microsoft.Extensions.Configuration`, `Microsoft.Extensions.Configuration.Abstractions`, `Microsoft.Extensions.Configuration.Binder`, `Microsoft.Extensions.Configuration.CommandLine`, `Microsoft.Extensions.Configuration.EnvironmentVariables`, `Microsoft.Extensions.Configuration.FileExtensions`, `Microsoft.Extensions.Configuration.Json`, `Microsoft.Extensions.Configuration.UserSecrets`, `Microsoft.Extensions.DependencyInjection`, `Microsoft.Extensions.DependencyInjection.Abstractions`, `Microsoft.Extensions.DependencyInjection.AutoActivation`, `Microsoft.Extensions.Diagnostics`, `Microsoft.Extensions.Diagnostics.Abstractions`, `Microsoft.Extensions.Diagnostics.ExceptionSummarization`, `Microsoft.Extensions.FileProviders.Abstractions`, `Microsoft.Extensions.FileProviders.Physical`, `Microsoft.Extensions.FileSystemGlobbing`, `Microsoft.Extensions.Hosting`, `Microsoft.Extensions.Hosting.Abstractions`, `Microsoft.Extensions.Http`, `Microsoft.Extensions.Http.Diagnostics`, `Microsoft.Extensions.Http.Resilience`, `Microsoft.Extensions.Logging`, `Microsoft.Extensions.Logging.Abstractions`, `Microsoft.Extensions.Logging.Configuration`, `Microsoft.Extensions.Logging.Console`, `Microsoft.Extensions.Logging.Debug`, `Microsoft.Extensions.Logging.EventLog`, `Microsoft.Extensions.Logging.EventSource`, `Microsoft.Extensions.ObjectPool`, `Microsoft.Extensions.Options`, `Microsoft.Extensions.Options.ConfigurationExtensions`, `Microsoft.Extensions.Options.DataAnnotations`, `Microsoft.Extensions.Primitives`, `Microsoft.Extensions.Resilience`, `Microsoft.Extensions.Telemetry`, `Microsoft.Extensions.Telemetry.Abstractions`, `Microsoft.ML.Tokenizers`, `Pgvector`, `Pgvector.Dapper`, `runtime.native.System.Data.SqlClient.sni`, `System.CommandLine`, `System.Data.SqlClient`, `System.Diagnostics.DiagnosticSource`, `System.Diagnostics.EventLog`, `System.Threading.RateLimiting`, `YamlDotNet` |
| Apache-2.0 | `AspNetCore.HealthChecks.NpgSql`, `AspNetCore.HealthChecks.Uris`, `Dapper`, `ModelContextProtocol`, `ModelContextProtocol.AspNetCore`, `ModelContextProtocol.Core`, `OpenTelemetry`, `OpenTelemetry.Api`, `OpenTelemetry.Api.ProviderBuilderExtensions`, `OpenTelemetry.Exporter.OpenTelemetryProtocol`, `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Instrumentation.AspNetCore`, `OpenTelemetry.Instrumentation.Http` |
| BSD-3-Clause | `Polly.Core`, `Polly.Extensions`, `Polly.RateLimiting` |
| Microsoft .NET Library License | `runtime.win-arm64.runtime.native.System.Data.SqlClient.sni`, `runtime.win-x64.runtime.native.System.Data.SqlClient.sni`, `runtime.win-x86.runtime.native.System.Data.SqlClient.sni` |
| PostgreSQL | `Npgsql`, `Npgsql.OpenTelemetry` |
| BSD-2-Clause | `Markdig` |

</details>

<details>
<summary>All 70 Python packages in the ingest image</summary>

| Licence | Packages |
|---|---|
| MIT | `annotated-types`, `anthropic`, `anyio`, `beautifulsoup4`, `charset-normalizer`, `docstring_parser`, `filelock`, `filetype`, `h11`, `jiter`, `markdown2`, `markdownify`, `narwhals`, `onnxruntime`, `pip`, `platformdirs`, `pydantic`, `pydantic-settings`, `pydantic_core`, `PyYAML`, `RapidFuzz`, `setuptools`, `soupsieve`, `typing-inspection`, `urllib3`, `wcwidth`, `wheel` |
| BSD-3-Clause | `click`, `cloudpickle`, `fsspec`, `httpcore`, `httpx`, `idna`, `joblib`, `protobuf`, `psutil`, `pyasn1_modules`, `pycparser`, `python-dotenv`, `scikit-learn`, `scipy`, `threadpoolctl`, `websockets` |
| Apache-2.0 | `distro`, `flatbuffers`, `ftfy`, `google-auth`, `google-genai`, `hf-xet`, `huggingface_hub`, `indra-ocr`, `marker-pdf`, `openai`, `opencv-python-headless`, `pdftext`, `requests`, `surya-ocr`, `tenacity` |
| Apache-2.0 and CNRI-Python | `regex` |
| Apache-2.0 or BSD-2-Clause | `packaging` |
| Apache-2.0 or BSD-3-Clause | `cryptography` |
| BSD-2-Clause | `pyasn1` |
| BSD-3-Clause and 0BSD and MIT and Zlib and CC0-1.0 | `numpy` |
| BSD-3-Clause and Apache-2.0 | `pypdfium2` |
| MIT or Apache-2.0 | `sniffio` |
| MIT-0 | `cffi` |
| MIT-CMU | `pillow` |
| MPL-2.0 | `certifi` |
| MPL-2.0 and MIT | `tqdm` |
| PSF-2.0 | `typing_extensions` |

Some of these bundle further libraries; their notices are inside the image, next to each package in `/usr/local/lib/python3.11/site-packages`.

</details>

The ingest image is built on Debian 12 (`python:3.11-slim-bookworm`) and the server image on Ubuntu 24.04 (Microsoft's `aspnet:10.0`). Their system packages come under many licences, the GPL and LGPL among them. Inside an image, `dpkg-query -W` lists the packages and `/usr/share/doc/<package>/copyright` holds each licence.

## License

See [`LICENSE`](LICENSE).
