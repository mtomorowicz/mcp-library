# Changelog

What changed for people who run mcp-library, newest first. Each version's section is also the text of its [release](https://github.com/mtomorowicz/mcp-library/releases).

## v0.3.0 (2026-12-20)

**Upgrading on a Linux server:** to get the name, add `docker-compose.mdns.yml` to `COMPOSE_FILE` in `.env` and run `docker compose up -d`; `LIBRARY_HOSTNAME` chooses another name, one label and `.local`; with a name from your own DNS there the service announces nothing and says so. That is what `init` writes for a new installation. With the proxy, a `LIBRARY_HOSTNAME` that is set makes it answer to that one name only, as before.

### Added

- The stack has a name on the network: `http://mcp-library.local:8322` works from every computer on it, with nothing set up on them or on the router. A new service, `library-mdns`, answers to the name over mDNS from the host itself; `docker-compose.mdns.yml` runs it, and `init` writes it and the name into `.env` for a server (`--hostname` for another name). Linux hosts only; with Docker Desktop the computer's own name stays the address. [How it works](https://github.com/mtomorowicz/mcp-library/blob/main/docs/operations.md#the-name-on-the-network).

### Changed

- Converting a PDF on Docker Desktop is as fast as on a Linux server: marker now reads a copy of the file on the container's own disk. It opens the PDF once per page, and an open from a Windows folder costs fifty times what it costs from a Linux disk; a 528-page book went from 3 min 42 s to 2 min 1 s on the same machine. The output is identical.
- The README's install steps say that they are the same on Linux and on Windows with Docker Desktop, and that `tar` is built into Windows. The `init` examples are told apart by server and workstation, not by operating system.

## v0.2.0 (2026-12-18)

The library gets a web UI: add books, search, read, and see what is running, without the command line.

**Upgrading from v0.1.1 or earlier:** add `WEB_PASSWORD=` with at least 10 characters to `.env` before `docker compose up -d`. Without it only the web UI stays down; your agents notice nothing.

### Added

- A web UI, `library-web`, on port 8322: add books by dropping files on the page and follow their progress; browse the shelf, where every book is drawn as a chip, search and read, remove a book, and see what is running, with a live chart of CPU and GPU load. It can be used from the keyboard. Set `WEB_PASSWORD` in `.env` to sign in; `WEB_PORT` changes the port. [Every page explained](https://github.com/mtomorowicz/mcp-library/blob/main/docs/web-ui.md).
- `init` writes `.env` for a new installation, with generated passwords and token: no file to edit before the first start. `gpus` lists the GPUs with the UUIDs for the GPU setting.
- `docker-compose.proxy.yml`, optional: the web UI and the MCP server on port 80 of one address, at `/` and `/mcp`.
- A new service, `library-worker`, adds and removes books in the background, one job at a time.

### Changed

- Only one thing at a time writes to the shelf. `add`, `index`, `reindex`, `generate-index` and `remove` stop with a message while another of them, or the worker, is busy.
- `example.env` has working defaults for the data root and the GPU, so a new installation only needs its secrets. Your own `.env` is not affected.
- `remove` also takes the book out of `library://index`, where agents still saw it.
- `usage` names the searches and reads of the web UI on a line of their own and leaves them out of the agents' figures; `--include-ui` counts them in.

### Fixed

- PDFs keep their figures: pictures, screenshots and drawings are now in the chapters, with their captions. Text that was read inside a screenshot no longer stands between the paragraphs. Books that are on the shelf already need [one more conversion](https://github.com/mtomorowicz/mcp-library/blob/main/docs/adding-books.md#converting-a-book-again).
- The documented restore left out the vector index, which made search slower. The commands are corrected. If you ever restored a backup, run [the one that builds the index](https://github.com/mtomorowicz/mcp-library/blob/main/docs/operations.md#backups) once; it does nothing when the index is there.

## v0.1.1 (2026-12-17)

A licensing release. Search, ingest and the database work exactly as in v0.1.0, and there is nothing to change in your `.env`.

### Added

- Both images now contain the licence and copyright notice of every .NET library in them, next to the project's own licence, under `/licenses`.
- `THIRD-PARTY-NOTICES.md` lists every .NET and Python package with its version and licence. It replaces the package tables in the README.

## v0.1.0 (2026-12-17)

The first release: your EPUBs and PDFs, searchable by your AI agent, on your own hardware.

### Highlights

- **Hybrid search with reranking.** Vector search and full-text search run side by side, and a reranker picks the best of both.
- **Four tools for the agent:** `search_library`, `read_section`, `get_toc` and `list_books`, plus `library://index`, an overview of the shelf. Access needs a bearer token.
- **EPUB and PDF to clean chapter Markdown,** with code blocks and tables kept whole. Duplicates are spotted, and an EPUB replaces the PDF of the same book.
- **One command adds books:** `docker compose run --rm library-ingest add`. With `--dry-run` it first shows what it would do.
- **Optional summaries and tags,** written by any chat model behind an OpenAI-compatible endpoint.
- **A backup every night.** A run missed while the machine was off is made up for at the next start, and a failed dump never replaces a good one.
- **Ways to measure it:** `eval` scores search quality on your own questions, `usage` reports what agents asked, and there is an optional Grafana dashboard.
- **Nothing to build.** Ready-made images and one small archive with the compose files.

### Good to know

- You need an NVIDIA GPU with about 6 GB of free memory. The RTX 20, 40 and 50 series need [one small change](https://github.com/mtomorowicz/mcp-library/blob/v0.1.0/docs/operations.md#another-gpu).
- The models that convert PDFs have a licence that limits commercial use; see [Models](https://github.com/mtomorowicz/mcp-library/blob/v0.1.0/README.md#models). EPUB conversion does not use them.
