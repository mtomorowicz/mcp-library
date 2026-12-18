// Keys, and the link between a list and the chip drawn from it.
const ROWS = "main :is(.books a, .hits h2 a, .chapters a.title, .chips.wide a)";
const active = () => localStorage.getItem("keys") !== "off";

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

/** The line at the foot names the keys, or only offers them again. */
function legend() {
    const line = document.querySelector(".keys");
    if (line) {
        line.classList.toggle("off", !active());
        line.querySelector("[data-keys]").textContent = active() ? "turn off" : "turn the keys on";
    }
}

document.addEventListener("click", event => {
    if (event.target.closest?.("[data-keys]")) {
        localStorage.setItem("keys", active() ? "off" : "on");
        legend();
    }
});
Blazor.addEventListener("enhancedload", legend);
legend();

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
    rows[Math.min(Math.max(from + step, 0), rows.length - 1)].focus();
}

/** Marks the row of a book, and its core on the processor. */
function choose(row, lead) {
    const processor = document.querySelector("main > chip-package");
    const before = document.querySelector(".books li.current");
    if (processor && row !== before) {
        before?.classList.remove("current");
        row?.classList.add("current");
        processor.show(row ? new URL(row.querySelector("a").href).pathname.split("/")[2] : null, lead);
    }
}

for (const type of ["focusin", "pointerover"]) {
    document.addEventListener(type, event => {
        if (!(event.target instanceof Element) || event.target.closest("chip-package")) {
            return;
        }
        // With the mouse elsewhere the row that has the focus counts.
        choose(event.target.closest(".books li") ?? document.activeElement.closest(".books li"), true);
        const chapter = event.target.closest(".chapters li, .reader aside li")?.querySelector("a");
        document.querySelector("chip-die[data-named], .reader aside chip-die")?.show?.(chapter ? Number(new URL(chapter.href).pathname.split("/")[3]) : blockUnder(event));
    });
}

/** The chapter whose block on the chip is under the mouse. */
function blockUnder(event) {
    const block = event.composedPath().find(e => e instanceof Element && e.matches("a[data-chapter]"));
    return block ? Number(block.dataset.chapter) : null;
}

document.addEventListener("chip", event => choose(document.querySelector(`.books a[href="/books/${CSS.escape(event.detail ?? "")}"]`)?.closest("li") ?? null, false));
