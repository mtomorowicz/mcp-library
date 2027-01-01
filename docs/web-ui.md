# The web UI

When you need this: you want to use the library from a browser, or wonder what something on a page means.

It is at `http://mcp-library.local:8322` on a Linux server, which [announces the name itself](operations.md#the-name-on-the-network), at `http://<server>:8322` everywhere, or at `http://<server>/` with [the proxy](operations.md#one-address-without-a-port). Everything the pages load comes from your own server, so they work without internet access, on a phone too.

![The start page: a search box, the books as the cores of one processor, and the list of titles](images/web-ui-shelf.webp)

## Signing in

There is one password for everybody, `WEB_PASSWORD` in `.env`. `init` generates it and prints it once.

- A browser stays signed in for 14 days, and longer while you keep coming back. A restart of `library-web` signs everybody out, and so does the button at the top right for your browser.
- Ten attempts a minute are allowed from one address.
- To change the password, edit `.env` (at least 10 characters) and run `docker compose up -d`.
- Whoever has the password can add and remove books and see the token of the MCP server. It travels over plain HTTP, so keep the web UI on a network you trust.

## Shelf

The start page has a search box over all books and the list of titles. Filter the list by title or author or by subject. Subjects exist only with [summaries and tags](summaries-and-tags.md) set up.

Next to the list stands the whole shelf as one processor, with a core for each book. Point at a core to see which book it is, and click to open it.

A book marked **not indexed yet** is converted but cannot be searched; `docker compose run --rm library-ingest index` finishes it.

## Search

![Search results: each passage with its place in the book and a chip with the chapter lit up](images/web-ui-search.webp)

The page runs the same search as your agent's `search_library` and shows up to eight passages, with at most three from one book. Choose a book or a subject to search only there.

- **Books with a match** counts the passages found in each book. A click searches that book alone, without the limit of three.
- **The heading** opens the chapter at the passage.
- **The chip** beside a passage is its book, with the chapter it comes from lit up.
- **The score** is the ranking model's, from 0 to 1. While one of the two models is down, the scores are on another scale and much smaller.
- **Quotes, `-word` and `OR`** work for the half of the search that looks for exact words. `-word` leaves out passages with that word, so put a command-line flag you are looking for in quotes: `TLC "-deadlock"`. Operators and single letters (`[]<>P`, `x'`) are not words; they are found by meaning only.

When the search model is down, the page says so and looks for the exact words only.

## Books and chapters

![A book's page: its chip, with the chapters as named blocks](images/web-ui-book.webp)

A book's page shows its chip, with a block for each chapter as large as its text, and the chapters as a list. Point at a block or a chapter to find one from the other. With summaries set up, there is one for the book and a line for each chapter. **Not searched** marks the cover, the index and similar pages: you can read them, but no search finds them. **Conversion notes**, when a book has any, say what its conversion dropped or guessed; [Adding books](adding-books.md#conversion-notes) lists what each means.

![A chapter with a figure, and the chapters of the book beside it](images/web-ui-reader.webp)

The text is the converted Markdown, the same your agent reads, with its tables, code and pictures. Formulas of a PDF appear as their LaTeX source, such as `$A_k$`. A picture whose file is missing in the data root is replaced by its description.

## Adding and removing books

**Add books** takes EPUBs and PDFs by drag and drop, as many at once as you like, and shows for each whether it is being read, indexed or summarised. Once the upload is through, you can close the page; the server goes on. [Adding books](adding-books.md#in-the-browser) explains what to do when a file needs details, is on the shelf already or fails. A book that was added with **conversion notes** is on the shelf; the notes say what to look at. The page lists the newest twenty jobs; **Show older jobs** under them brings the earlier ones.

**Remove this book…** is at the bottom of the book's page. The file is kept; see [Removing a book](adding-books.md#removing-a-book).

## Status

![The Status page with the live chart of CPU and GPU load](images/web-ui-status.webp)

- **Under the hood** is a live chart of how busy the CPU and each GPU were in the last three minutes, with the step of the running job behind it. Point at it for the figures of one moment, or select it and use the arrow keys. They are for the whole machine, with everything that runs on it. With Docker Desktop, CPU and memory are those of its Linux virtual machine.
- **The table of services** says what is up, and why not if something is down:

  | Down | What it means |
  |---|---|
  | Database, `postgres` | only the Status page works |
  | Database version, `schema` | the database is older than this release; `library-mcp` or `library-worker` updates it when it starts |
  | Search model, `tei-embed` | search finds exact words only, and no book can be added |
  | Ranking model, `tei-rerank` | search works, with a rougher order |
  | Adding and removing books, `library-worker` | jobs wait until it is back |

  `docker compose logs <service>` has the details. For the database version, look at `library-mcp`.
- **GPUs** lists every card. A badge marks the one that runs the search models, when `TEI_GPU` (`TEI_GPU_UUID` with Docker Desktop) holds its UUID.
- **Connect an agent** has the command for Claude Code with your server's name in it, and behind a click with the token too. For other clients see [Registering a client](mcp-server.md#registering-a-client).

## Keyboard

| Key | Does |
|---|---|
| `/` | goes to the search box |
| `j`, `k` | next and previous book, passage or chapter in a list; scrolls where there is no list |
| `Enter` | opens it |
| `1` to `4` | Shelf, Search, Add books, Status |
| `[`, `]` | previous and next chapter |
| `Esc` | leaves a text field, so that the other keys work again |

**Turn off** at the bottom of every page switches these keys off in that browser.

## Good to know

- With "reduce motion" set in the operating system, nothing moves by itself. Without WebGL the chips are drawn flat.
- Searches and opened chapters are logged under the name `library-web`, and [the usage report](mcp-server.md#the-usage-log) keeps them apart from those of your agents.
- `WEB_PORT` changes the port and `Web__MaxUploadMb` the size limit of a file; both are in [Settings](operations.md#settings).
