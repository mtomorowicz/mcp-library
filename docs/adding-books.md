# Adding books

When you need this: new EPUB or PDF files should go on the shelf, or a file was skipped and you want to know why.

## The short way

Copy the files into `<data root>/raw` and run the four steps in one go:

```bash
tar czf - -C /path/to/new-books . | ssh <server> 'tar xzf - -C <data root>/raw'   # or any other copy
scripts/add-books.sh --dry-run           # what convert would do with raw/: Planned, Unchanged, Duplicate, NeedsMetadata
scripts/add-books.sh                     # convert, index, generate-index (when LITELLM_URL is set), status
scripts/add-books.sh /path/to/new-books  # the same, after copying the EPUBs and PDFs in that folder into raw/
```

Each step is incremental, so the same command serves one new book or a batch of fifty. `status` should end with no missing chapters. The MCP server picks new books up on its own.

The ingest CLI does the same in one command. A book that fails is listed at the end and the others still reach the index (exit 1); a database or embedding server that stops answering ends the run (exit 2), and the next run continues where it stopped:

```bash
scripts/ingest.sh add --dry-run
scripts/ingest.sh add
```

`add` also takes files and folders, as paths inside the container, and copies them into `raw/` first.

The steps are also available one at a time:

```bash
scripts/ingest.sh convert --dry-run
scripts/ingest.sh convert
scripts/ingest.sh index
scripts/ingest.sh generate-index
scripts/ingest.sh status
```

On a machine with pandoc installed, `dotnet run --project src/Library.Ingest -- convert <data root>/raw` converts EPUBs without the container. PDFs need marker, which only the container has.

## What convert does

`convert` takes a file or a folder and defaults to `<data root>/raw`. For every file it writes one Markdown file per chapter, an `assets/` folder and a `book.json` manifest under `<data root>/md/<slug>/`.

Before anything is converted, every file is hashed and probed:

- A file whose hash already has a manifest is `Unchanged` and skipped.
- The probe reads the identity: EPUB metadata, or for a PDF the Info dictionary plus the ISBNs and the copyright year on its first fifteen pages (through `pdftotext`).
- A second copy of a book already on the shelf, by a shared ISBN or by a near-identical title and first author, is `Duplicate` and not converted. One exception: an EPUB of a book held as a PDF replaces it under the same slug, because the EPUB conversion is the better one.
- A PDF with neither an Info title nor an ISBN is `NeedsMetadata` and skipped (see below).
- A file that fails is reported with its reason; the rest of the batch continues.

Then EPUBs convert `Conversion:Parallelism` (8) at a time, and PDFs one by one through marker, whose OCR and layout models run on the CPU with `INDRA_THREADS` (16) onnxruntime threads, at a minute or two per book. Prefer EPUB where a book exists in both formats.

| Option | Effect |
|---|---|
| `--dry-run` | probe and report every file, convert nothing; the way to check a folder of PDFs before an overnight marker run |
| `--force` | convert even when the hash is known, and convert a duplicate under a `-2` slug |
| `--title`, `--author` (repeatable), `--slug` | use these instead of the file's own metadata; a single file only |

## Files that need metadata

A PDF with no Info title and no ISBN is reported as `NeedsMetadata`, because a title guessed from the first page makes a stray slug. Push such a file through by hand:

```bash
scripts/ingest.sh convert /data/library/raw/scan.pdf --title "The Real Title" --author "First Author" --slug the-real-title
```

The overrides are refused for a directory.

## Chapters, front matter, language, year

- Front and back matter that the table of contents names as such (cover, title page, copyright, dedication, contents, acknowledgements, praise, about the author, index, bibliography, references, notes, glossary, licence pages, "also by" lists) is kept as a chapter but not indexed. In a PDF, contents pages whose lines marker renders as headings are folded into the front matter instead of becoming one stub chapter per entry.
- The language comes from the EPUB's `dc:language`. When it is missing, and for PDFs, a stop-word vote over the text decides and a warning says so; `en` when undecided. It is written to `book.json`, where it can be corrected, and `index` uses it to pick the PostgreSQL text-search configuration (`english`, `german`, ... or `simple` for languages without a stemmer), so each book's chunks are stemmed in their own language. The query itself is parsed with the English configuration. `status` shows the language per book.
- The year of a PDF is the latest four-digit year on a copyright line of the page that carries the ISBN; other pages are ignored. EPUBs use their metadata date.

## Removing a book

`scripts/ingest.sh remove <slug>` drops a book from the index; `--files` also deletes its Markdown folder. Delete or replace the source file in `raw/` as well, or the next `convert` brings it back. A PDF that an EPUB replaced keeps its slug, so nothing needs removing.

## Notes

- Without `pdftotext` on the PATH, a PDF is known by its Info dictionary alone, so duplicates by ISBN are not caught. The convert image carries it.
- Slugs come from the main title, ASCII only; `C#` becomes `c-sharp` and `C++` becomes `c-plus-plus`. A publisher's build marker in a PDF Info title (`/ v2`, `- MEAP v10`) is cut.
- `<data root>/raw-pdf/`, when present, holds PDF copies of books the shelf has as EPUBs. It is a regression check for the duplicate probe only (`convert --dry-run <data root>/raw-pdf` must report every file as a duplicate) and is never converted.
