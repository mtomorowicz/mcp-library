# mcp-library

**Give your AI agent a library card.**

[![CI](https://github.com/mtomorowicz/mcp-library/actions/workflows/ci.yml/badge.svg)](https://github.com/mtomorowicz/mcp-library/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/mtomorowicz/mcp-library?include_prereleases&filter=v*)](https://github.com/mtomorowicz/mcp-library/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

You own a shelf of great technical books. Your AI agent has read none of them, so it guesses or searches the web.

mcp-library puts the shelf within its reach. Drop in your EPUBs and PDFs, connect Claude Code or another [MCP](https://modelcontextprotocol.io) client, and the agent finds the right passage, reads the section around it, and tells you the book and chapter it came from. It all runs on your own hardware.

```text
> a sphere visits a square

 1  flatland  ch. 3 › PART II: OTHER WORLDS › Section 18. How I came to Spaceland, and what I saw there
    An unspeakable horror seized me. There was a darkness; then a dizzy, sickening sensation of…
```

## Why you might like it

- **Finds meaning and exact words.** Vector and full-text search run side by side, and a reranker picks the best of both. On a shelf of about 55 books, the right chapter is in the top three for 99 % of the test questions, in under 300 ms at p95.
- **Reads like a person.** The agent starts from a hit and opens the whole section, the chapter or the table of contents, instead of living off snippets.
- **Takes real books.** EPUB and PDF become clean chapter Markdown with code blocks and tables kept whole. Duplicates are spotted, and an EPUB replaces its PDF twin.
- **Private by design.** Embedding, reranking and PDF conversion run locally. There is no account and no cloud service. Summaries are optional and use whichever chat model you point them at.
- **Easy to run.** One small archive and `docker compose up -d`. One command adds books.

## Install

You need:

- **Docker with Compose.**
- **An NVIDIA GPU** that Docker can use (on Linux through the [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html)), with about 6 GB of free memory; 8 GB or more is comfortable. The RTX 30 series works as it is, and the RTX 20, 40 and 50 series need [one small change](docs/operations.md#another-gpu). The GTX 10 series and older do not work.
- **RAM:** about 0.5 GB per CPU thread plus 1 GB for the two model servers, so 9 GB on a 16-thread machine. [One setting](docs/operations.md#hardware) lowers it on machines with many threads.

[Hardware](docs/operations.md#hardware) has the measurements.

1. Download `mcp-library-deploy-<version>.tar.gz` from the [releases](https://github.com/mtomorowicz/mcp-library/releases) and unpack it into a folder of its own:

   ```
   mkdir mcp-library
   tar -xzf mcp-library-deploy-<version>.tar.gz -C mcp-library
   cd mcp-library
   cp example.env .env
   ```

2. Edit `.env`. Set `PG_PASSWORD`, `LIBRARY_TOKEN` (16 characters or more) and `LIBRARY_DATA_ROOT`, the folder for your books and everything made from them. Then, depending on the machine:
   - **Linux server:** set `TEI_GPU` to the GPU's UUID from `nvidia-smi -L`, and `TEI_MODELS` to a folder for the models.
   - **Windows or Linux workstation with Docker Desktop:** set `TEI_GPU_UUID` to that UUID and `COMPOSE_FILE=docker-compose.yml,docker-compose.local.yml`.

3. Start it. The first start downloads the images and a few gigabytes of models:

   ```
   docker compose up -d
   ```

4. Add books, from any folder. Put yours in place of `/path/to/books`:

   ```
   docker compose run --rm -v "/path/to/books:/books:ro" library-ingest add /books
   ```

5. Connect your agent. For Claude Code:

   ```
   claude mcp add --transport http library http://<server>:8321/mcp --header "Authorization: Bearer <LIBRARY_TOKEN>"
   ```

   For GitHub Copilot, in VS Code or on the command line, follow [these three steps](docs/mcp-server.md#github-copilot).

Now ask it something your books know. Any other client that speaks MCP over Streamable HTTP and can send a header connects the same way.

## Commands

Run them in the folder with the compose files. They are the same on Windows and Linux.

| To do this | Run |
|---|---|
| Start, or apply a change in `.env` | `docker compose up -d` |
| Stop | `docker compose down` |
| See what is running | `docker compose ps` |
| Follow a service's log | `docker compose logs -f library-mcp` |
| Check the server's health | `curl -sS http://<server>:8321/healthz` |
| Add everything in `<data root>/raw` | `docker compose run --rm library-ingest add` |
| See first what `add` would do | `docker compose run --rm library-ingest add --dry-run` |
| List the shelf | `docker compose run --rm library-ingest status` |
| Try a search | `docker compose run --rm library-ingest search "your question"` |
| Remove a book | `docker compose run --rm library-ingest remove <slug>` |
| Back up the database now | `docker compose run --rm backup once` |
| Measure search quality | `docker compose run --rm library-ingest eval` |
| See every ingest command | `docker compose run --rm library-ingest --help` |

- **Books for a remote server:** copy them over first with `scp -r books <server>:/tmp/books`, then run the `add` command from step 4 there with `/tmp/books`.
- **From cron or a script,** where there is no terminal, add `-T` after `run`.
- **Never use `docker compose down -v`** unless you want to start over: on a workstation it deletes the database, and it can delete the downloaded models.
- **Your own settings,** such as another port or GPU image, go in a compose file of your own, added to the end of `COMPOSE_FILE`. An upgrade never touches that file or `.env`.

## Upgrade

Back up, unpack the new archive over the folder, and start again:

```
docker compose run --rm backup once
tar -xzf mcp-library-deploy-<version>.tar.gz -C .
docker compose --profile ingest pull
docker compose up -d
```

The release notes list files that are no longer needed.

### Roll back

Unpack the previous version's archive over the folder and run the same last two commands. The database stays as it is, since each release can work with the schema of the next one.

## What the agent gets

| Tool or resource | For |
|---|---|
| `search_library` | ranked passages for a question, with book, chapter, heading path and excerpt |
| `read_section` | the Markdown of a chapter, or a slice of it around a hit |
| `get_toc` | a book's chapters with ordinal, title and size |
| `list_books` | the shelf, filtered by a text or a tag |
| `library://index` | the shelf in one line per book: title, authors, year, slug, tags, summary |
| `library://index/{slug}` | one book: summary, description, chapters with one-line summaries |

The server also tells the agent what is on the shelf, so it knows when to look there before searching the web.

## How it works

```text
EPUB, PDF ──► chapter Markdown ──► sections ──► embeddings ──► PostgreSQL + pgvector
                                                                        │
agent ──► MCP server ──► vector + full-text search ──► reranker ──► passages with their source
```

| Role | Model | Runs on |
|---|---|---|
| Embeddings | `BAAI/bge-m3` | one GPU, through Hugging Face Text Embeddings Inference |
| Reranking | `BAAI/bge-reranker-v2-m3` | the same GPU |
| Summaries and tags, optional | any chat model behind an OpenAI-compatible endpoint | wherever you run it |

pandoc converts EPUBs and marker converts PDFs, on the CPU. The services are written in C# on .NET 10.

## Documentation

- [Adding books](docs/adding-books.md): conversion, duplicates, files that need metadata, removing a book.
- [Indexing and search](docs/indexing-and-search.md): chunking, embedding, the search pipeline, the status report.
- [Evaluation](docs/evaluation.md): the query set, the gate, the report, drafting queries from usage.
- [Summaries and tags](docs/summaries-and-tags.md): the two-level index, the summary cache, the tag vocabulary.
- [MCP server](docs/mcp-server.md): tools, server instructions, registering a client, the usage log.
- [Operations](docs/operations.md): settings, backups and restore, switching models, metrics, the data root, publishing a release.

## Development

You need the .NET 10 SDK and Docker. To run the stack from a checkout, work in `deploy/`: copy `example.env` to `.env`, set it up as in [Install](#install), and also set `LIBRARY_VERSION=dev` and add `docker-compose.dev.yml` to the end of `COMPOSE_FILE`. Then `docker compose up -d` builds the images from your source.

```
dotnet test --filter "Category!=Eval&Category!=Converter"
```

runs what CI runs. The `Converter` tests also need `pandoc` and `pdftotext` on the `PATH`, and the `Eval` tests need a running stack with books; without them they skip.

```text
src/Library.Core            domain, contracts, chunking (no I/O)
src/Library.Infrastructure  Postgres store and migrations, TEI clients, converters, Markdown parsing
src/Library.Ingest          the ingest commands
src/Library.Mcp             the MCP server (ASP.NET Core, Streamable HTTP)
tests/                      unit, integration (Testcontainers) and MCP contract tests
deploy/                     compose files, backup script, metrics configuration and dashboard
tools/                      the conversion base image (pandoc, marker, pdftotext)
docs/                       the documentation above
```

Found a bug or missing something? [Open an issue](https://github.com/mtomorowicz/mcp-library/issues). Coding conventions are in [`CLAUDE.md`](CLAUDE.md). Please never put commercial book content in an issue, a test or a pull request.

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
