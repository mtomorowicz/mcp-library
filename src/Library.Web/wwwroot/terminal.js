// What only the Terminal theme has: keys, the preview pane of the shelf, and the position in the status line.
const ROWS = "main :is(.books a, .hits h2 a, .chapters a.title, .chips.wide a)";
const active = () => document.documentElement.dataset.theme === "terminal";
const say = text => {
    const position = document.querySelector("[data-position]");
    if (position) {
        position.textContent = text;
    }
};

document.addEventListener("keydown", event => {
    if (!active() || event.ctrlKey || event.metaKey || event.altKey || event.defaultPrevented) {
        return;
    }
    if (event.target.closest("input, select, textarea")) {
        if (event.key === "Escape") {
            event.target.blur();
        }
        return;
    }
    const action = {
        "/": ask,
        j: () => move(1),
        k: () => move(-1),
        "[": () => document.querySelector("main a[rel=prev]")?.click(),
        "]": () => document.querySelector("main a[rel=next]")?.click(),
    }[event.key] ?? (/^[1-4]$/.test(event.key) ? () => document.querySelectorAll(".bar nav a")[event.key - 1]?.click() : null);
    if (action) {
        event.preventDefault();
        action();
    }
});

function ask() {
    const input = document.querySelector("main .ask input:not([type=hidden])");
    if (input) {
        input.focus();
        input.select();
    } else {
        document.querySelector(".bar nav a[href='/search']")?.click();
    }
}

function move(step) {
    const rows = [...document.querySelectorAll(ROWS)];
    if (rows.length === 0) {
        scrollBy({ top: step * 120 });
        return;
    }
    // Goes on from the row under the mouse when none has the focus.
    const now = rows.findIndex(row => row === document.activeElement);
    const from = now >= 0 ? now : rows.findIndex(row => row.closest("li.current"));
    const next = now < 0 && from <= 0 ? 0 : Math.min(Math.max(from + step, 0), rows.length - 1);
    rows[next].focus();
    say(`${next + 1}/${rows.length}`);
}

/** Marks the book and shows its cover and summary beside the list. */
function select(link) {
    const pane = document.querySelector(".preview");
    const row = link?.closest("li");
    if (!pane || !row || !active() || (row.classList.contains("current") && pane.childElementCount > 0)) {
        return;
    }
    document.querySelector(".books li.current")?.classList.remove("current");
    row.classList.add("current");
    pane.replaceChildren(...[".cover", "strong", ".by", ".peek > span", ".peek small"].map(part => row.querySelector(part)?.cloneNode(true)).filter(Boolean));
}

for (const type of ["focusin", "pointerover"]) {
    document.addEventListener(type, event => select(event.target instanceof Element ? event.target.closest(".books a") : null));
}

function position() {
    const article = document.querySelector("article.text");
    if (active() && article) {
        const room = document.documentElement.scrollHeight - innerHeight;
        say(room > 0 ? `${Math.round(100 * scrollY / room)} %` : "");
    }
}
addEventListener("scroll", position, { passive: true });

function start() {
    say("");
    select(document.querySelector(".books a"));
    position();
}
start();
// The first is Blazor's, after it changed the page without loading it; the second comes from app.js.
Blazor.addEventListener("enhancedload", start);
document.addEventListener("themechange", start);
