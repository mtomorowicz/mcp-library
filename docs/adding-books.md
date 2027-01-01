# Adding books

When you need this: new EPUB or PDF files should go on the shelf, or a file was skipped and you want to know why.

## In the browser

Drop the files on the **Add books** page of the web UI. The report below the drop zone says what became of each one:

- **Needs details:** the file carries neither a title nor an ISBN. Fill in the form, at least the title, and it is queued again.
- **Already on the shelf:** the report links the book. If it is a different one after all, the same form adds it anyway.
- **Failed:** the reason is in the report. **Try again** queues the file once more.

How busy the machine is while a job runs is on the [**Status** page](web-ui.md#status), in a live chart with the step the job is at.

A file is recognised by its content, not its name, and may have up to 500 MB (`Web__MaxUploadMb` in `.env`). A name that `raw/` already holds is refused, and nothing is overwritten. An upload that breaks off leaves nothing behind.

## From the terminal

`add` converts, indexes and summarises new books and ends with the state of the shelf. Run it in the folder with the compose files:

```bash
docker compose run --rm -v "/path/to/books:/books:ro" library-ingest add /books   # copies the EPUBs and PDFs into raw/ first
docker compose run --rm library-ingest add                                        # takes what is already in <data root>/raw
docker compose run --rm library-ingest add --dry-run                              # only reports: Planned, Unchanged, Duplicate, NeedsMetadata
```

`-v` makes a folder of the host visible in the container as `/books`; paths given to the ingest commands are always paths inside the container, where the data root is `/data/library`. Git Bash on Windows rewrites such paths, so put `MSYS_NO_PATHCONV=1` in front of the command there, or use PowerShell.

For a remote server, copy the books over first, then run the first command there:

```bash
scp -r books <server>:/tmp/books
```

Every step is incremental, so the same command serves one new book or a batch of fifty. The summaries run only when `LITELLM_URL` is set. A book that fails is listed at the end and the others still reach the index (exit 1); a database or embedding server that stops answering ends the run (exit 2), and the next run continues where it stopped. `status` should end with no missing chapters. The MCP server picks new books up on its own.

The steps are also available one at a time:

```bash
docker compose run --rm library-ingest convert --dry-run
docker compose run --rm library-ingest convert
docker compose run --rm library-ingest index
docker compose run --rm library-ingest generate-index
docker compose run --rm library-ingest status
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

## Figures

Pictures of an EPUB are copied as they are. A picture or frame that an EPUB only links to, on the internet or anywhere outside the book, is not fetched; a picture's description stands in for it. In a PDF the converter looks for pictures and for drawings made of lines and areas, and saves each as an image above or below its caption, as in the book. Text inside a figure is part of the image and cannot be searched; the caption can. Tables and listings stay text. A page that was scanned has no separate figures: it becomes text.

## Converting a book again

A file that is on the shelf is skipped. `--force` converts it once more, for instance to get the figures of a PDF that was added with v0.1.1 or earlier:

```bash
docker compose run --rm library-ingest convert /data/library/raw/book.pdf --force
docker compose run --rm library-ingest index
```

`index` embeds only the passages that changed. If you typed in the title or the authors when you added the book, give them again with `--title`, `--author` and `--slug`, as below; the slug is the last part of the book's address in the web UI.

A PDF does not need marker a second time when only its chapters are to be cut again, for instance after a release that improved how chapters are found. A conversion keeps marker's output beside the chapters as `_marker.md`, and `resplit` cuts the book from it in seconds, without a GPU:

```bash
docker compose run --rm library-ingest resplit --dry-run   # Planned: would change; Unchanged: comes out the same
docker compose run --rm library-ingest resplit              # every PDF book, or --book <slug> for one
docker compose run --rm library-ingest index
```

`resplit` keeps the book's details as they are in `book.json`, a corrected language included, and its pictures. A book whose chapters come out the same is not touched. The chapter files and the chapter list in `book.json` are written anew, so a chapter edited by hand is put back to what marker's output gives, and so is a `skip_index` changed by hand. An EPUB has no `resplit`: `convert --force` does the same for it in seconds. With summaries set up, run `generate-index` after `index`.

## Files that need metadata

A PDF with no Info title and no ISBN is reported as `NeedsMetadata`, because a title guessed from the first page makes a stray slug. Push such a file through by hand:

```bash
docker compose run --rm library-ingest convert /data/library/raw/scan.pdf --title "The Real Title" --author "First Author" --slug the-real-title
```

The overrides are refused for a directory.

## Chapters, front matter, language, year

- An EPUB is cut into chapters by its table of contents. When several entries point into one file, the file is cut at their anchors, so each chapter gets its own text; a numbered section such as "1.1" never starts a chapter. A part divider ("Part 2") opens the chapter after it, together with the epigraph under it, unless the book has nothing but parts or calls its chapters "Section 1", "Section 2": then those are the chapters. With no usable table of contents, the first heading of each document names a chapter, and a warning in the log says so.
- A PDF is cut at its numbered chapters, at appendices ("Appendix A", or "A …", "B …" under a heading "Appendix") and at headings followed by "This chapter covers". A chapter number printed above the title ("Chapter 1", then "A Little Simple Math") is joined with it. A PDF with none of these is cut at its top-level headings. "References" at the end of every chapter stays inside the chapter; only the last one, with no chapter after it, is back matter.
- Front and back matter that the table of contents names as such (cover, title page, copyright, dedication, contents, acknowledgements, praise, about the author, index, bibliography, references, notes, glossary, licence pages, "also by" lists) is kept as a chapter but not indexed. The name has to be the title, alone or joined to another ("Notes and References", "Index of Terms"); "Index Funds" or "References and Borrowing" is a chapter like any other. In a PDF, contents pages whose lines marker renders as headings are folded into the front matter instead of becoming one stub chapter per entry.
- A book of formulas or specifications converts best from an EPUB. In a PDF, a typeset specification arrives as paragraphs, not as a code block, because the page shows no code; its formulas are kept as LaTeX between `$` signs, a displayed one between two lines of `$$`, and a line marker took for a heading is turned back into text when it has the shape of a definition, a declaration or a formula (`Init ≜ x = 0`, `module HourClock`, a line with two logical operators). A title that only mentions an operator stays a heading.
- The language comes from the EPUB's `dc:language`. When it is missing, and for PDFs, a stop-word vote over the text decides and a warning says so; `en` when undecided. It is written to `book.json`, where it can be corrected, and `index` uses it to pick the PostgreSQL text-search configuration (`english`, `german`, ... or `simple` for languages without a stemmer), so each book's chunks are stemmed in their own language. A query is parsed once for each language on the shelf and matched against each book in that book's language. `status` shows the language per book.
- The year of a PDF is the latest four-digit year on a copyright line of the page that carries the ISBN; other pages are ignored. EPUBs use their metadata date.

## Conversion notes

A conversion that dropped or guessed something says so, one sentence each: under the book in the output of `convert` and `add` (lines that start with `!`), under the book in the job on the **Add books** page, and on the book's own page. They are kept in the book's `book.json` as `warnings`. A note is a reason to look at the book, not a failure: the book is on the shelf and searchable.

| Note | What to check |
|---|---|
| The first numbered chapter is not chapter 1 | The earlier chapters are probably in the front matter, which is not searched. Not said when searched chapters without a number come before it: those are the earlier chapters. |
| A chapter number is missing between two others | Its text is probably at the end of the chapter before it. Common in a PDF whose chapter heading was drawn as a picture. When a chapter without a number stands between the two, the note says that this chapter may be the missing one. |
| The front matter is more than a fifth of the book | A chapter without a number, such as an introduction, may be inside it. |
| No chapters were found, or nothing is searched | The book is one chapter, or every chapter title reads as front or back matter. |
| A chapter has almost no text | Under 100 tokens: a page of pictures, or text that did not come through. |
| Tables could not be kept as text | `[TABLE]` stands where they were; the chapters are named. |
| Files of the reading order are not in the book | The EPUB names files it does not contain; that text is missing. |
| No table of contents | The EPUB's chapters are cut at the first heading of each file. |
| No chapter title has a number (PDF) | Where the chapters begin was judged from the headings alone: look at the chapter list. |
| The language was read from the text, or could not be told | Correct `language` in `book.json` if it is wrong, then run `index`. |

A book converted before v0.4.0 has no list; its page shows what its chapters alone tell, the first five rows. A note about the language is settled in `book.json`. The others describe the file the book came from: a better copy, such as an EPUB in place of a PDF, is what changes them.

## Removing a book

**In the browser,** "Remove this book…" on the book's page takes it off the shelf and moves its source file to `raw/.removed/`. Nothing deletes it there, so you can still bring the book back.

**From the terminal,** `docker compose run --rm library-ingest remove <slug>` drops a book from the index; `--files` also deletes its Markdown folder. Delete or replace the source file in `raw/` as well, or the next `convert` brings it back. A PDF that an EPUB replaced keeps its slug, so nothing needs removing.

## Notes

- Without `pdftotext` on the PATH, a PDF is known by its Info dictionary alone, so duplicates by ISBN are not caught. The convert image carries it.
- Slugs come from the main title, ASCII only; `C#` becomes `c-sharp` and `C++` becomes `c-plus-plus`. A publisher's build marker in a PDF Info title (`/ v2`, `- MEAP v10`) is cut.
- `<data root>/raw-pdf/`, when present, holds PDF copies of books the shelf has as EPUBs. It is a regression check for the duplicate probe only (`docker compose run --rm -v <data root>/raw-pdf:/books library-ingest convert --dry-run /books` must report every file as a duplicate) and is never converted.
