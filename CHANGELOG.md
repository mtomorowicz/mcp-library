# Changelog

What changed for people who run mcp-library, newest first. Each version's section is also the text of its [release](https://github.com/mtomorowicz/mcp-library/releases).

## v0.5.0 (2027-01-01)

**Upgrading:** nothing to run: the database and the index stay as they are. To get a link to the web UI in every search hit, set `WEB_URL=http://<server>:8322` in `.env` before `docker compose up -d`.

### Added

- A search tells an agent how far to trust it. `search_library` answers with `confidence` (`high`, `medium` or `low`, from the best rerank score), and `low` means the shelf probably does not cover the question: the agent is told to say so or look elsewhere instead of stretching a weak passage. `reranked: false` says that the reranker did not answer and the order is rougher; the web UI's Search page shows a notice then.

- A search hit links to its passage in the web UI. Set `WEB_URL` in `.env` to the address people open the web UI at (`http://<server>:8322`) and every hit over MCP carries `url`, so an agent can hand the reader a link that opens the chapter at the passage.

- A fifth tool, `find_related`: give it a search hit and it returns the passages nearest in meaning from the other books, so an agent can compare what several books say about one thing. It uses the vectors the index already holds and needs no model server.

- `search_library` takes `tag`, which keeps a search to the books on one subject, the same tags `list_books` filters by. A tag no book carries is answered with the tags in use.

- `get_toc` gives each chapter's one-line summary where `generate-index` has written one, so an agent picks a chapter from one call.

- `read_section` reads the chapters that are kept out of search: a preface, the references, the index. It used to answer with an empty text. The answer says `skip: true`, and a long one is continued with `fromChunk` like any chapter.

### Changed

- The MCP server starts and stays up without the model servers. It used to wait for both to be healthy and to fail when the embedding server did not answer at start-up; now reading, `lexical` search and `find_related` work meanwhile, `/healthz` answers 200 with `Degraded` and names the server that is away, and the embedding model is checked as soon as its server answers. `/healthz` still answers 503 without Postgres.

- `index` no longer embeds text again that only moved inside its book. When `resplit` or a new conversion shifts the chapters, the chunks keep the vectors they had and only new text goes to the model; the table of an `index` run counts them under `reused`.

- `index` reads every chapter file of a book before it writes any of it, so a book with a missing chapter file fails as a whole and stays as it was.

- The excerpt of a search hit is the part of the passage where the words of the question stand, not its first 1,200 characters. It begins with "…" when it is not the start of the passage.

## v0.4.0 (2027-01-01)

**Upgrading:** run `docker compose run --rm library-ingest index` once. It embeds nothing and takes seconds: it reads each book's chapter numbers from its chapter titles. Until then citations name every chapter by its title.

### Changed

- A citation names the chapter the way the book does. "ch. 7" used to be the chapter's place in the converted book, which is the book's chapter 6 when an unnumbered chapter comes before it, and every appendix was cited with the number after the last chapter. Search hits now carry a ready `citation` ("Title, ch. 6 › heading", or "Title, Appendix A Setup › heading" where the book gives no number), agents are told to cite with it, and the web UI shows the same. `chapter` in a hit is unchanged: it is what `read_section` takes. `get_toc` lists each chapter's `number` beside its `ordinal`.

### Added

- Conversion notes: a conversion says what it dropped or guessed, one sentence each, such as a chapter number that is missing between two others, a first chapter that is not chapter 1, tables that could not be kept as text, a chapter with almost no text, or a language read from the text. `convert` and `add` print them under the book, the **Add books** page shows them in the job, and the book's page lists them; they are kept in `book.json`. A book already on the shelf shows on its page what its chapters alone tell. [What each note means](https://github.com/mtomorowicz/mcp-library/blob/main/docs/adding-books.md#conversion-notes).

- `resplit` cuts PDF books into chapters again from marker's output, which every conversion keeps beside the chapters, with the chapter rules of the installed version. It takes seconds and needs neither marker nor a GPU, where converting a PDF again takes minutes. `--dry-run` lists the books that would change; a book whose chapters come out the same is left alone. Run `index` after it. [Converting a book again](https://github.com/mtomorowicz/mcp-library/blob/main/docs/adding-books.md#converting-a-book-again).

### Fixed

- A PDF whose chapter numbers are printed large beside the heading keeps its chapter titles and numbers. Such titles used to come out as "1Starting a Journey", "0Crossing Rivers" for chapter 10 or "6 Reading 6 the Ground", and the chapters had no number to cite. For a book already on the shelf, run `resplit` and then `index`.

- A PDF chapter headed by nothing but "Chapter 3" keeps that as its title. It used to be called "Chapter", like every other chapter of such a book.

- Converting a book again no longer empties its folder when the old one cannot be removed, for instance because a file in it is open in another program. The old folder is now removed only after the new one is in place.

- A chapter whose title only begins like front or back matter ("References and Borrowing", "Index Funds", "Notes on the Synthesis of Form", "Acknowledging Uncertainty") is indexed. It used to be kept out of search as if it were the book's references or index. A book on the shelf gets such a chapter back when it is [converted again](https://github.com/mtomorowicz/mcp-library/blob/main/docs/adding-books.md#converting-a-book-again) and indexed.

## v0.3.2 (2027-01-01)

**Upgrading:** run `docker compose run --rm library-ingest index` once. It embeds every book again, because the way long listings and small sections are cut into passages changed; until then the books keep their old passages and search works as before. The conversion fixes below reach a book that is on the shelf only when it is [converted again](https://github.com/mtomorowicz/mcp-library/blob/main/docs/adding-books.md#converting-a-book-again); books that convert well today need nothing.

### Changed

- The containers that convert books (`library-worker`, and `library-ingest` for the commands) see only `raw/`, `md/`, `index/` and `eval/` of the data root, no longer the database folder and the dumps beside them, and run without the privileges a container gets by default. They read files anybody with the web password can upload. A command that was given a path elsewhere under `/data/library` now needs that folder passed with `-v`, like any other folder of the host.
- A new install keeps the two model servers on the machine itself: the `.env` that `init` writes has `TEI_BIND_ADDRESS=127.0.0.1`. They take no password and listened on every interface, like the web UI. An existing `.env` is left as it is; add that line to it unless another machine uses ports 8081 and 8082, and [set the LAN address there](https://github.com/mtomorowicz/mcp-library/blob/main/docs/operations.md#evaluation-from-a-workstation) for an evaluation run from a workstation.

### Added

- A `formal-methods` tag (TLA+, PlusCal, model checking, temporal logic, proofs about programs and protocols) in the "Software" group, so such books are grouped in what agents are told about the shelf. A new book gets it when it is added; `generate-index` without `--book` tags the whole shelf again against the new list (one model call per book, chapter summaries are kept).
- The web reader shows a formula (`$…$`, `$$…$$`) as the book wrote it. Read as ordinary text, the underscores of one formula turned the text up to the next one into italics, and backslashes in front of braces were lost. Formulas are shown as LaTeX source, not typeset.

### Fixed

- An EPUB can no longer make the converter copy a file from outside the book into the book's pictures, or call an address. v0.3.1 emptied the links it recognised, but a `<base>` element in the page turned an innocent-looking picture name into any file the worker could read or any address, and a tag that holds `src=` inside another attribute, or a deliberately malformed one, was not recognised at all. pandoc now reads the page it is given and nothing else; the book's pictures are copied by the library itself.
- A small EPUB can no longer fill the worker's disk: a book that unpacks to more than 2 GB is refused while it is being unpacked (`Conversion__MaxUnpackedMb` changes the limit). The upload limit only bounded the file itself.
- A PDF or an EPUB written to keep the converter busy no longer holds the whole queue for minutes or hours: thousands of titles, headings or code blocks that are never closed, a table cell with an unclosed code block and a page of spaces, or a line of thousands of picture openings are now read in a second or two. As a second guard, every pattern the converter runs over the text of a book gives up after ten seconds, and an EPUB that takes more than 30 minutes altogether is given up (`Conversion__EpubTimeoutMinutes` changes that; an ordinary book takes seconds). Either way that book fails with an error and the queue goes on.
- An EPUB whose package file or table of contents nests its elements a hundred thousand deep no longer ends the worker or keeps it busy for minutes: more than 200 levels are refused. A table of contents like that is ignored, as one that is not XML is.
- Text that only looks like a picture link is left as the book wrote it: in inline code, and in a code block inside a list or a quotation. It used to be replaced by the picture's description.
- A code block inside a numbered step, a list or a quotation is a code block for the chunker and the reader as well: it is not cut in the middle, it carries no `code` label, and the text after a block that opens a numbered step is no longer taken for code up to the next block.
- The title of a link or a picture in an EPUB (the text a browser shows as a tooltip) is no longer carried into the chapter. pandoc writes a title as it stands, so one could hold a picture link of its own, which then stood in the chapter text and in what search returns.
- A struck-out text that begins with a tilde ("~~~/.config/old~~ is gone") is text. It was read as the start of a code block, and everything after it in the chapter as code. A code block inside a quotation that nothing closes ends with the quotation.
- A picture a page names many times is read once; one larger than 64 MB is left out, with its description in its place.
- A book folder whose `book.json` cannot be read (a typo after editing it by hand is enough) is no longer taken for the leftover of a failed run and replaced by the next book with that title or `--slug`. The new book gets the next free name, and `--slug` with that name is refused.
- A code block with a one-letter CSS class such as `c` or `r` and nothing else is no longer labelled as that language; `language-c` and `sourceCode r` still are.
- A listing an EPUB frames in a table of one cell, or sets beside a column of line numbers, is a code block with its lines. It used to become one line of inline code in a table, with the line numbers as a second one.
- An EPUB whose table of contents is not well-formed XML (an `&nbsp;` is enough) or whose manifest names one id twice is converted; its chapters come from the other table of contents or from its headings. It used to fail.
- An EPUB whose table of contents points at an anchor with a space or a non-English letter in its name is cut into chapters there. The chapters used to run together under the title of the first.
- An EPUB whose reading order names no file of the book fails with a message saying so, instead of becoming a book with no chapters.
- The title of a PDF keeps its brackets: "Programming (2nd Edition) in C" was cut to "Programming (2nd Edition".
- Books converted side by side no longer fail now and then on a busy machine. The folder they share under `md/` was removed whenever one of them finished; it now stays, empty.
- `convert --slug` refuses a name that is not a slug and a slug that is another book's. `--slug ../raw` deleted the folder of uploaded books, and the slug of a book on the shelf replaced that book without a word.
- `convert --force` converts a book back into the folder it is in. A book that lives under a slug given by hand, or an EPUB that took over the folder of a PDF, was converted into a second folder named after its title, and the old one stayed.
- `reindex --reason model` works on a shelf of more than 64 books with summaries. It sent every summary to the embedding server in one request, which the server refuses above 64, so the command would have ended in an error with the summaries still on the old model.
- In the web UI, an address with a value that makes no sense (`/login?wrong=x`, `?chunk=abc` on a chapter) opens the page instead of the error page. The sign-in page answered so to anybody, with an error in the log each time.
- In the web UI, the form that adds a book again with a title, or as a wrong duplicate, queues it once. Sent a second time from a page that was still open, or after the back button, it queued the book again.
- The Status page keeps updating when it reads the index file at the moment `generate-index` replaces it.
- On the Add page, files dropped while an upload is on its way get a line saying so, also after leaving the page and coming back, and an answer that did not come from the library (a proxy's page) no longer blocks uploads until the page is reloaded.
- In the web UI, "Skip to the content" moves to the content of the page you are on, and "Reload the page" in the connection-lost banner reloads that page. Both led to the Shelf.
- Search reads code in a question as code. A minus counted as "without the next word" wherever it stood, so `x' = x - 1` left out every passage with a 1 in it, and `-deadlock` on its own returned fifty arbitrary passages that do not mention it. Now a minus excludes only at the start of a word or of a quoted phrase (`zebra -stripes`, `zebra -"painted overnight"`), not behind a bracket (`Len(s)-1`, `(-deadlock)`), and a question made of excluded words alone looks for those words. To find a command-line flag next to other words, quote it: `TLC "-deadlock"`.
- A question made of operators or single letters (`[]<>P`, `<<a, b>>`) no longer pulls in passages that merely contain a lone "p" or "b". It is answered by meaning, and `search_library` with `mode="lexical"` says that there is no word to look up instead of returning nothing. A word written with a sign inside it (`k-means`, `A/B testing`, `I/O`) is looked up as that word. A query is read up to its first 8,000 characters, and the usage log keeps the first 2,000 characters of a long argument instead of all of it.
- A whole page pasted as a question can no longer fail the search or hold the database for seconds: the exact-word half reads its first 40 words, counted as the database counts them, so a pasted table row is not one word.
- A long listing is cut into passages between its definitions. A specification or program longer than one passage was cut wherever the passage was full, between the name of a definition and its body as readily as anywhere else; now the cut falls on a blank line, or in front of a line that starts in the first column, when there is one in the second half of the passage. A displayed formula longer than a passage stays a formula in every piece.
- A short section is no longer joined to a neighbour when the two together are longer than 1,000 tokens, the most a passage may hold; it stays on its own when neither neighbour has room. Only a single line that is longer by itself still makes a longer passage.
- A PDF with a blank page is converted. marker stopped on a page with nothing on it and the whole book failed.
- A PDF that prints "Chapter 1", or only "1", above the chapter's title names its chapters by their titles. They were all called "Chapter", or "1", "4".
- A PDF whose appendices are headed "A The Grammar", "B …" under a page "Appendix" keeps them as chapters that are indexed. After a "References" heading they became part of the index at the back of the book, which search does not read.
- In a PDF, a line of a specification that stands alone (`Init ≜ x = 0`, `module HourClock`, a numbered formula) is text again instead of a heading, so it no longer splits the section it stands in or appears in a passage's heading path. A title that only mentions an operator stays a heading.
- Formulas of a PDF typeset with TeX can be read and searched: `h r = 1 2` inside a formula is `hr = 12` again, and the pairs of characters such a PDF carries for one symbol are that symbol again (`∆=` ≜, `6=` ≠, `7→` ↦, `∈/` ∉, `✷` □, `✸` ◇). A displayed formula gets its `$$` on lines of their own, which is what the reader shows as a formula and the index keeps in one piece.
- Two books whose titles begin alike are two books. "Programming Rust" and "Programming Ruby", "C How to Program" and "C++ How to Program", or the C-syntax and P-syntax editions of one manual counted as the same book when the author matched or neither file named one, and the second was reported as a duplicate and never converted. Titles now match only when their words do; a long word may differ in one letter past its first two ("Programer" and "Programmer", not "The Reasoned Schemer" and "The Seasoned Schemer"). A copy whose title carries more of the subtitle than the other ("The Hard Parts" and "The Hard Parts: Modern Trade-Off Analyses") is still the same book, and so is "4th Edition" beside "Fourth Edition".
- A displayed formula of an EPUB (MathML) keeps the label `math` on its block.
- An EPUB table whose cells hold a line break, a list, a code block or more than one paragraph keeps its content. Such a table was replaced by the word `[TABLE]` and everything in it was lost, to search and to the reader; on a shelf of four books that was 96 tables of 121. A table inside another table still cannot be written, and the conversion log now names the chapter it is in.
- Every code block of an EPUB is a fenced block. A block the book marks up as `<pre><code>` without a class came out indented, and an indented block could be cut in the middle when the chapter was split into passages. The language of a block is kept when the book names it on the inner element (`<code class="language-python">`) or after another class (`class="sourceCode zig"`), and TLA+, PlusCal, Alloy, Promela, Coq, Lean, Isabelle, OCaml, Prolog, Zig and Nim are languages the converter knows.

## v0.3.1 (2026-12-22)

**Upgrading:** run `docker compose run --rm library-ingest index` once. It embeds every book again, because the way chapters are cut into passages was corrected; until then the books keep their old passages and search works as before. The conversion fixes below reach a book that is on the shelf only when it is [converted again](https://github.com/mtomorowicz/mcp-library/blob/main/docs/adding-books.md#converting-a-book-again); books that convert well today need nothing.

### Fixed

- An EPUB that keeps several chapters in one file is cut where its table of contents says each chapter begins. Until now the whole file went under the title of its first entry: a Project Gutenberg book could file half its text under "The Full Project Gutenberg License", and the licence itself was indexed as part of the last chapter. The licence is now a chapter of its own that is not indexed.
- An EPUB with no table of contents, or one that points nowhere, is no longer one unindexed "Front matter" chapter that search never sees. Its chapters come from the first heading of each document; with no headings either, the book is one chapter under its own title.
- An EPUB whose table of contents lists a part and the part's first chapter in the same file keeps that chapter. A book made of parts only ("Part 1", "Part 2", "Part 3") gets one chapter per part instead of a single one, and a book that calls its chapters "Section 1", "Section 2" keeps them and their numbers.
- A PDF without chapter numbers is cut at its top-level headings even when it has a "Contents" or "Copyright" heading. Such a book used to become one chapter named "Contents" that was not indexed.
- In a PDF, a heading that ends in a colon no longer swallows the code block, list, table or picture under it. The code block lost its opening line, and every `#` comment in it became a heading.
- A PDF with "References" at the end of every chapter keeps its chapter titles; chapters were named "2 References", "3 References".
- Headings that end in `C#` or `F#` keep the `#`, in chapter titles and in search results. A code block that shows another code block (four backticks around three, or `~~~` around backticks) stays one block; lines starting with `#` inside it were read as headings.
- Titles in Cyrillic, Greek, Chinese or any other non-Latin script are compared by their letters. Every such book counted as a duplicate of the first one on the shelf.
- Two books whose titles differ only in a number are two books: "C# 10 in a Nutshell" and "C# 12 in a Nutshell", volume 1 and volume 2, second and third edition. So are a title and the same title with an edition or a volume behind it ("Model Checking" and "Model Checking: Second Edition").
- A PDF author written surname first with an initial ("Martin, Robert C.") is one author, not two.
- Two new books with the same title, converted in one run, can no longer take the folder of a third book that is on the shelf under the numbered name.
- An EPUB document saved as windows-1252 or ISO-8859-1 keeps its accented letters and dashes.
- An EPUB can no longer make the converter call addresses on the internet or on your network. Pictures and frames that a book linked to instead of carrying them were downloaded while it was converted, from wherever the book said, and each one that did not answer held the conversion up. Now only the book's own files are read, and a linked picture is replaced by its description.
- The title of a PDF comes from its information dictionary and not from the first bookmark in the file, which could name a book "Cover" or "Chapter 1".
- EPUBs converted side by side no longer fail now and then with "access denied" or a missing folder: one book's cleanup could delete the folder the next one had just started in.
- A PDF conversion that is stopped for taking too long no longer leaves a copy of the PDF in the worker's `/tmp` for as long as the container lives.
- Full-text search finds books that are not in English. The query was always read as English, so "procesy" was looked up as "procesi" and a Polish, German or French book matched by meaning only, never by its exact words. The query is now read in the language of each book.
- A rerank or embedding server that accepts a request and never answers no longer fails the search. After the timeout a search returns its results unranked by the reranker, and `search_library` says the embedding server is unavailable and that `mode="lexical"` still works; both used to end in an error.
- `library://index` lists every indexed book. It served the file from the last `generate-index` run as it was, so a book added without a summary model, or indexed with `index`, was missing from the shelf agents read, and a removed one could stay on it.
- `generate-index --book`, and so every `add`, no longer reads the whole shelf and asks the model for the missing summaries of every other book. The other books' lines come from the database.
- A summary cache file cut short by a crash no longer stops `generate-index` for good; it is written again, and cache files are replaced in one step.
- An upload that claims to be an EPUB cannot make the server unpack gigabytes to find out: the check reads the first bytes of the `mimetype` entry only.
- Web UI: while the database is older than the release, the Status page keeps its styles, scripts and chart. They were refused together with the pages that need the database, so the one page that explains the wait came up bare.
- Web UI: "Try again" under a removal that failed goes away once the book was removed by a later job. It stayed for good, and pressing it later removed whatever had been added under that name since.
- Web UI: when a job cannot be queued because the database is down, the Add books page says so. The page used to stop answering without a word; any page that does stop after an error now says that and offers a reload.
- Web UI: jobs older than the newest twenty can be reached with "Show older jobs", and with them the files that still wait for their details.
- Backups: the newest three dumps stay whatever their age (`BACKUP_KEEP_MIN`), and a dump less than half the size of an earlier one deletes nothing and logs a warning. Deleting by age alone could leave a single dump after a month off, and replaced every real dump with an empty one within two weeks of a database losing its books.
- Backups: a failed dump is tried again every 30 minutes (`BACKUP_RETRY_MINUTES`) instead of the next night, the service stops at once when asked to and takes its half-written file along, and a file left by a killed run is removed.
- The name on the network comes back after an interface does. When a network interface went away and returned with the address it had, `library-mdns` did not listen on it again, and `mcp-library.local` stopped resolving on that network until the service was restarted.
- `library-mdns` answers a query that was sent straight to the host only from the host itself or one of its networks, and refuses packets that claim more records or longer names than they can hold. Until now anybody who could reach UDP port 5353 got an answer sent to whatever address the query named, and one small packet could make the service build megabytes of text.
- Grafana listens on `BIND_ADDRESS` like the other services. With `docker-compose.observability.yml` it was open on every interface whatever that setting said.
- Web UI: a file of an upload that cannot be put in `raw/` is reported next to its name. The whole upload failed, and the files before it stayed in `raw/` with no job to add them.

### Changed

- The time a request to the embedding or rerank server may take is a setting: `Models__AttemptTimeoutSeconds` (10) and `Models__TotalTimeoutSeconds` (30) in `.env`. The values are the ones that applied before; the two-minute and one-minute timeouts in the code never took effect.
- `list_books` reads the chapter counts of all books in one query instead of one per book.
- `TEI_BIND_ADDRESS` in `.env` sets the interface of the two model servers alone. They take no password and listened wherever the web UI does; `TEI_BIND_ADDRESS=127.0.0.1` keeps them to the host. Unset, nothing changes.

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
