# mcp-library

**Give your AI agent a library card.**

[![CI](https://github.com/mtomorowicz/mcp-library/actions/workflows/ci.yml/badge.svg)](https://github.com/mtomorowicz/mcp-library/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/mtomorowicz/mcp-library?include_prereleases&filter=v*)](https://github.com/mtomorowicz/mcp-library/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

You own a shelf of great technical books. Your AI agent has read none of them, so it guesses or searches the web.

mcp-library puts the shelf within its reach. Drop in your EPUBs and PDFs, connect Claude Code or another [MCP](https://modelcontextprotocol.io) client, and the agent finds the right passage, reads the section around it, and tells you the book and chapter it came from. It all runs on your own hardware.

```text
> a sphere visits a square

 1  flatland  ch. 18 › Section 18. How I came to Spaceland, and what I saw there
    An unspeakable horror seized me. There was a darkness; then a dizzy, sickening sensation of…
```

## Why you might like it

- **Finds meaning and exact words.** Vector and full-text search run side by side, and a reranker picks the best of both. On a shelf of about 55 books, the right chapter is in the top three for 99 % of the test questions, in under 300 ms at p95.
- **Reads like a person.** The agent starts from a hit and opens the whole section, the chapter or the table of contents, instead of living off snippets.
- **Takes real books.** EPUB and PDF become clean chapter Markdown, with code blocks and tables kept whole and the figures in their place. Duplicates are spotted, and an EPUB replaces its PDF twin.
- **Yours to read, too.** The web UI searches the shelf just as the agent does, opens the chapter at the passage, adds books by drag and drop, and shows how busy the machine is.
- **Private by design.** Embedding, reranking and PDF conversion run locally. There is no account and no cloud service. Summaries are optional and use whichever chat model you point them at.
- **Easy to run.** One small archive and `docker compose up -d`. Add, search and remove books from the terminal if you prefer.

## Install

You need:

- **Docker with Compose.**
- **An NVIDIA GPU** that Docker can use (on Linux through the [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html)), with about 6 GB of free memory; 8 GB or more is comfortable. The RTX 30 series works as it is, and the RTX 20, 40 and 50 series need [one small change](docs/operations.md#another-gpu). The GTX 10 series and older do not work.
- **RAM:** about 6 GB for the two model servers. Converting a PDF runs on the CPU and needs several gigabytes on top of that while it lasts.

[Hardware](docs/operations.md#hardware) has the measurements.

The steps are the same on a Linux server and on a Windows workstation with Docker Desktop, in PowerShell. `tar` is built into Windows 10 and later, so the archive needs no extra tool.

1. Download `mcp-library-deploy-<version>.tar.gz` from the [releases](https://github.com/mtomorowicz/mcp-library/releases) and unpack it into a folder of its own:

   ```
   mkdir mcp-library
   tar -xzf mcp-library-deploy-<version>.tar.gz -C mcp-library
   cd mcp-library
   ```

2. Let `init` write the settings file, `.env`, with generated passwords. `--data-root` is the folder for your books and everything made from them.

   On a server:

   ```
   docker run --rm -v "${PWD}:/setup" ghcr.io/mtomorowicz/library-ingest:<version> init --out /setup --data-root /data/library
   ```

   On a workstation with Docker Desktop, with a folder of the host as the data root, here on Windows:

   ```
   docker run --rm -v "${PWD}:/setup" ghcr.io/mtomorowicz/library-ingest:<version> init --out /setup --docker-desktop --data-root C:/data/library
   ```

   It prints the password of the web UI and the token for your agent. Both are in `.env` too.

3. Only if the machine has more than one GPU: list them, and put the UUID of the one to use into `.env`, as `TEI_GPU` on a server or `TEI_GPU_UUID` with Docker Desktop.

   ```
   docker run --rm --gpus all ghcr.io/mtomorowicz/library-ingest:<version> gpus
   ```

4. Start it. The first start downloads the images and a few gigabytes of models:

   ```
   docker compose up -d
   ```

5. Open `http://mcp-library.local:8322`, or `http://<server>:8322` with Docker Desktop, sign in with the password, and drop your books on the **Add books** page. A server announces the name itself, see [the name on the network](#the-name-on-the-network).

6. Connect your agent. The **Status** page shows the command for Claude Code with your server's name in it:

   ```
   claude mcp add --transport http library http://<server>:8321/mcp --header "Authorization: Bearer <LIBRARY_TOKEN>"
   ```

   For GitHub Copilot, in VS Code or on the command line, follow [these three steps](docs/mcp-server.md#github-copilot).

Now ask it something your books know. Any other client that speaks MCP over Streamable HTTP and can send a header connects the same way.

## Web UI

At `http://<server>:8322`, behind the one password in `.env`:

![The start page: a search box, the books as the cores of one processor, and the list of titles](docs/images/web-ui-shelf.webp)

- **Shelf** is the start page: a search box, and every book, to filter by title, author or subject. The whole shelf is drawn as one processor with a core for each book.
- **Search** shows the passages your agent would get and opens the chapter at the passage. Each book is drawn as a chip with a block for every chapter, and the one with the passage lights up.
- **A book's page** has its summary and its chapters, to read with their tables, code and pictures. It also removes the book.
- **Add books** takes EPUBs and PDFs by drag and drop, shows how far each one is, and asks for the title when a PDF does not carry one.
- **Status** has a live chart of CPU and GPU load, says which part is down and what is wrong with it, and has the command that connects an agent.

The pages work from the keyboard, on a phone and without internet access. They speak plain HTTP, like the rest of the stack, so keep them on a network you trust. [The web UI](docs/web-ui.md) shows every page, with the keys and the sign-in.

### The name on the network

On a Linux server the stack announces `mcp-library.local` itself, over mDNS, so `http://mcp-library.local:8322` works from every computer, phone and agent on the network without a DNS server, a router setting or a hosts file. Windows 10 and later, macOS, iOS and Linux desktops resolve such names by themselves; most Android browsers do not. `init` sets it up: `LIBRARY_HOSTNAME` in `.env` is the name, `--hostname` chooses another one, and `docker-compose.mdns.yml` in `COMPOSE_FILE` announces it. With Docker Desktop the stack cannot announce a name, and the computer's own name is the address instead. [How it works](docs/operations.md#the-name-on-the-network).

### One address without a port

Add `docker-compose.proxy.yml` to the end of `COMPOSE_FILE` in `.env` and run `docker compose up -d`. The web UI is then at `http://<server>/` and the MCP server at `http://<server>/mcp`, with the name above for `<server>` where it is set. Port 80 has to be free; the other ports keep working. [More about it](docs/operations.md#one-address-without-a-port).

## Commands

You can run the library from the terminal too. Run the commands in the folder with the compose files. They are the same on Windows and Linux.

| To do this | Run |
|---|---|
| Start, or apply a change in `.env` | `docker compose up -d` |
| Stop | `docker compose down` |
| See what is running | `docker compose ps` |
| Follow a service's log | `docker compose logs -f library-mcp` |
| Check the server's health | `curl -sS http://<server>:8321/healthz` |
| Add books from any folder | `docker compose run --rm -v "/path/to/books:/books:ro" library-ingest add /books` |
| Add everything in `<data root>/raw` | `docker compose run --rm library-ingest add` |
| See first what `add` would do | `docker compose run --rm library-ingest add --dry-run` |
| List the shelf | `docker compose run --rm library-ingest status` |
| Try a search | `docker compose run --rm library-ingest search "your question"` |
| Remove a book | `docker compose run --rm library-ingest remove <slug>` |
| Back up the database now | `docker compose run --rm backup once` |
| Measure search quality | `docker compose run --rm library-ingest eval` |
| See every ingest command | `docker compose run --rm library-ingest --help` |

- **Books for a remote server:** copy them over first with `scp -r books <server>:/tmp/books`, then run the first `add` command there with `/tmp/books`.
- **From cron or a script,** where there is no terminal, add `-T` after `run`.
- **In Windows PowerShell 5,** `curl` is an alias of another command: write `curl.exe`. PowerShell 7 does not have the alias.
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

The release notes say what changed and list files that are no longer needed. [`CHANGELOG.md`](CHANGELOG.md) has every version in one place.

### Roll back

Unpack the previous version's archive over the folder, then:

```
docker compose --profile ingest pull
docker compose up -d --remove-orphans
```

`--remove-orphans` stops the services that the older version does not have. Before you go back to v0.2.0 or earlier, take `docker-compose.mdns.yml` out of `COMPOSE_FILE`, and before v0.1.1 or earlier `docker-compose.proxy.yml` too. The database stays as it is, since each release can work with the schema of the next one.

## What the agent gets

| Tool or resource | For |
|---|---|
| `search_library` | ranked passages for a question, with book, chapter, heading path and excerpt |
| `read_section` | the Markdown of a chapter, or a slice of it around a hit |
| `find_related` | what the other books say about a hit: the passages nearest in meaning to it |
| `get_toc` | a book's chapters with ordinal, title and size |
| `list_books` | the shelf, filtered by a text or a tag |
| `library://index` | the shelf in one line per book: slug, tags, summary |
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

- [The web UI](docs/web-ui.md): every page, what the Status page reports, signing in, the keys.
- [Adding books](docs/adding-books.md): conversion, duplicates, figures, files that need metadata, converting again, removing a book.
- [Indexing and search](docs/indexing-and-search.md): chunking, embedding, the search pipeline, the status report.
- [Evaluation](docs/evaluation.md): the query set, the gate, the report, drafting queries from usage.
- [Summaries and tags](docs/summaries-and-tags.md): the two-level index, the summary cache, the tag vocabulary.
- [MCP server](docs/mcp-server.md): tools, server instructions, registering a client, the usage log.
- [Operations](docs/operations.md): settings, the proxy, backups and restore, switching models, metrics, the data root, publishing a release.

## Development

You need the .NET 10 SDK and Docker. To run the stack from a checkout, work in `deploy/`: make `.env` there with `init` of the latest release as in [Install](#install), then set `LIBRARY_VERSION=dev` and add `docker-compose.dev.yml` to the end of `COMPOSE_FILE`. Then `docker compose up -d` builds the images from your source.

```
dotnet test --filter "Category!=Eval"
```

runs what CI runs. The `Converter` tests among them need `pandoc`, `pdftotext` or marker on the `PATH` and skip without the tool they name; CI installs pandoc and `pdftotext`, so there only the marker tests skip. The `Eval` tests need a running stack with books.

```text
src/Library.Core            domain, contracts, chunking (no I/O)
src/Library.Infrastructure  Postgres store and migrations, TEI clients, converters, Markdown parsing
src/Library.Ingest          the ingest commands and the worker behind the web UI
src/Library.Mcp             the MCP server (ASP.NET Core, Streamable HTTP)
src/Library.Web             the web UI (Blazor)
tests/                      unit, integration (Testcontainers), MCP contract and web UI tests
deploy/                     compose files, proxy routes, backup script, metrics configuration and dashboard
tools/                      the conversion base image (pandoc, marker, pdftotext) and the finder of figures in PDFs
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
| [PDFium](https://pdfium.googlesource.com/pdfium/) through [pypdfium2](https://github.com/pypdfium2-team/pypdfium2) | reading PDF pages and finding the figures on them | BSD-3-Clause and Apache-2.0 |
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
| [Traefik](https://traefik.io/traefik/) | one address without a port, optional | MIT |
| [OpenTelemetry Collector](https://github.com/open-telemetry/opentelemetry-collector-contrib) | metrics, optional | Apache-2.0 |
| [Prometheus](https://prometheus.io) | metrics, optional | Apache-2.0 |
| [Grafana](https://grafana.com/oss/grafana/) | dashboard, optional | AGPL-3.0 |

### Fonts, in the web UI

| Component | Used for | Licence |
|---|---|---|
| [Mona Sans](https://github.com/github/mona-sans) | all text of the web UI except code | OFL-1.1 |

### Libraries

The three images are built with [.NET](https://github.com/dotnet/runtime) and open-source libraries, and marker brings its own Python packages. [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md) lists every one with its licence; it is also in each image, under `/licenses`.

The EPUB test fixtures and the books in the screenshots are public-domain books from [Project Gutenberg](https://www.gutenberg.org).

The ingest image is built on Debian 12 (`python:3.11-slim-bookworm`) and the images of the MCP server and the web UI on Ubuntu 24.04 (Microsoft's `aspnet:10.0`). Their system packages come under many licences, the GPL and LGPL among them. Inside an image, `dpkg-query -W` lists the packages and `/usr/share/doc/<package>/copyright` holds each licence.

## License

See [`LICENSE`](LICENSE).
