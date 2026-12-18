// The circuit board behind the pages. Parts are placed where there is no text, and the traces are
// routed as on a real board: from the legs of the chip on the page to the parts, on a grid, without crossings, around the text.

/** The eight directions in which a trace can run; odd ones are diagonal. */
const WAYS = [[1, 0], [1, 1], [0, 1], [-1, 1], [-1, 0], [-1, -1], [0, -1], [1, -1]];
const wayOf = (x, y) => WAYS.findIndex(([dx, dy]) => dx === Math.sign(x) && dy === Math.sign(y));
const BLOCKED = -1;
const PITCH = 13;

/** The same sequence every time, so the board of a page always looks the same. */
function sequence(seed) {
    return () => {
        seed = seed + 0x6d2b79f5 | 0;
        let t = Math.imul(seed ^ seed >>> 15, 1 | seed);
        t = t + Math.imul(t ^ t >>> 7, 61 | t) ^ t;
        return ((t ^ t >>> 14) >>> 0) / 4294967296;
    };
}

// The parts, in steps of the grid. size: the place a part takes, from its first pin. pins: x, y and the way out.
// draw gets a pen that knows where the part lies and how it is turned.
const range = (n, f) => Array.from({ length: n }, (_, i) => f(i));
const PARTS = {
    ic: n => ({
        name: "U", size: [-.5, -1, 5.5, n], pins: [...range(n, i => [0, i, -1, 0]), ...range(n, i => [5, i, 1, 0])],
        draw(pen) {
            pen.box(.9, -.7, 4.1, n - .3, .15);
            pen.ring(1.5, -.1, .18);
            range(n, i => [0, 5].forEach(x => pen.pad(x - .45, i - .2, x + .45, i + .2)));
        },
    }),
    chip: () => ({
        name: "C", size: [-.5, -.5, 2.5, .5], pins: [[0, 0, -1, 0], [2, 0, 1, 0]],
        draw(pen) {
            pen.pad(-.4, -.4, .4, .4);
            pen.pad(1.6, -.4, 2.4, .4);
            pen.line([.7, -.5], [1.3, -.5]);
            pen.line([.7, .5], [1.3, .5]);
        },
    }),
    crystal: () => ({
        name: "Y", size: [-.8, -1.2, 3.8, 1.2], pins: [[0, 0, -1, 0], [3, 0, 1, 0]],
        draw(pen) {
            pen.box(-.7, -1, 3.7, 1, 1);
            pen.ring(0, 0, .22);
            pen.ring(3, 0, .22);
        },
    }),
    can: () => ({
        name: "C", size: [-2, -2, 2, 2], pins: [[0, -2, 0, -1], [0, 2, 0, 1]],
        draw(pen) {
            pen.ring(0, 0, 1.7);
            pen.ring(0, 0, 1.3);
            pen.line([-.3, -.8], [.3, -.8]);
            pen.line([0, -1.1], [0, -.5]);
        },
    }),
    header: n => ({
        name: "J", size: [-.7, -.7, 1.7, n - .3], pins: range(n, i => [1, i, 1, 0]),
        draw(pen) {
            pen.box(-.6, -.6, 1.6, n - .4, .1);
            range(n, i => [0, 1].forEach(x => pen.ring(x, i, .24)));
        },
    }),
    // The contacts at the edge of a card that is pushed into a slot, with the gap that stops it going in the wrong way round.
    fingers: n => ({
        name: "J", size: [-.6, -.6, 1, n - .4], pins: range(n, i => [0, i, 1, 0]).filter(([, i]) => i !== Math.floor(n / 3)),
        draw(pen) {
            this.pins.forEach(([, i]) => pen.pad(-1.1, i - .28, .4, i + .28));
        },
    }),
    socket: () => ({
        name: "J", size: [-.5, -.8, 3.4, 5.8], pins: range(6, i => [3, i, 1, 0]),
        draw(pen) {
            pen.box(-1, -.6, 2.2, 5.6, .5);
            pen.box(-.4, .4, .9, 4.6, .3);
            range(6, i => pen.pad(2.4, i - .18, 3.3, i + .18));
        },
    }),
    antenna: () => ({
        name: "ANT", size: [-.6, -1, 9, 3], pins: [[0, 2, 0, 1]],
        draw(pen) {
            pen.line([0, 2], ...range(9, i => i % 2 === 0 ? [[i, 2], [i, 0]] : [[i, 0], [i, 2]]).flat().slice(1), [8, 0]);
        },
    }),
    hole: () => ({
        name: "", size: [-1.6, -1.6, 1.6, 1.6], pins: [],
        draw(pen) {
            pen.ring(0, 0, .75);
            pen.ring(0, 0, 1.35);
        },
    }),
};

class Board {
    /** @param area The board in pixels. @param pitch The distance of two traces. @param origin A point of the grid. */
    constructor({ left, top, right, bottom }, pitch, origin) {
        Object.assign(this, { area: { left, top, right, bottom }, pitch, random: sequence(7) });
        this.x0 = origin.x - Math.floor((origin.x - left) / pitch) * pitch;
        this.y0 = origin.y - Math.floor((origin.y - top) / pitch) * pitch;
        this.columns = Math.max(Math.floor((right - this.x0) / pitch) + 1, 0);
        this.rows = Math.max(Math.floor((bottom - this.y0) / pitch) + 1, 0);
        const size = this.columns * this.rows;
        // Whose a point is: nobody's, blocked, or that of a net.
        this.owner = new Int16Array(size);
        this.cost = new Int32Array(size);
        this.from = new Int32Array(size);
        this.way = new Int8Array(size);
        this.pins = [];
        this.names = {};
        this.traces = new Path2D();
        this.outlines = new Path2D();
        this.pads = new Path2D();
        this.labels = [];
    }

    x = column => this.x0 + column * this.pitch;
    y = row => this.y0 + row * this.pitch;
    inside = (column, row) => column >= 0 && row >= 0 && column < this.columns && row < this.rows;
    point = (column, row) => row * this.columns + column;

    /** Calls f for the points of a rectangle in pixels, grown by a part of the pitch. */
    cover(box, grow, f) {
        const g = grow * this.pitch;
        const [a, b] = [Math.ceil((box.left - g - this.x0) / this.pitch), Math.floor((box.right + g - this.x0) / this.pitch)];
        const [c, d] = [Math.ceil((box.top - g - this.y0) / this.pitch), Math.floor((box.bottom + g - this.y0) / this.pitch)];
        for (let row = Math.max(c, 0); row <= Math.min(d, this.rows - 1); row++) {
            for (let column = Math.max(a, 0); column <= Math.min(b, this.columns - 1); column++) {
                f(this.point(column, row));
            }
        }
    }

    block(box, grow) {
        this.cover(box, grow, i => this.owner[i] = BLOCKED);
    }

    /** A place where a trace can end. The way out of it is kept free for its own trace. */
    pin(column, row, dx, dy, part, start) {
        const pin = { id: this.pins.length + 1, column, row, dx, dy, part, start, x: this.x(column), y: this.y(row) };
        this.pins.push(pin);
        for (let step = 0; step < 3; step++) {
            const [c, r] = [column + dx * step, row + dy * step];
            if (this.inside(c, r) && (step === 0 || this.owner[this.point(c, r)] === 0)) {
                this.owner[this.point(c, r)] = pin.id;
            }
        }
    }

    /** Puts a part on the board, turned by quarters, when there is room for it and the ways out of it. */
    place(part, column, row, turns = 0, edge = false) {
        const turn = (x, y) => [[x, y], [-y, x], [-x, -y], [y, -x]][turns];
        const corners = [turn(part.size[0], part.size[1]), turn(part.size[2], part.size[3])];
        const [left, right] = [0, 1].map(k => Math[k ? "max" : "min"](corners[0][0], corners[1][0]) + column);
        const [top, bottom] = [0, 1].map(k => Math[k ? "max" : "min"](corners[0][1], corners[1][1]) + row);
        const room = edge ? 0 : 2;
        for (let r = Math.ceil(top - room); r <= bottom + room; r++) {
            for (let c = Math.ceil(left - room); c <= right + room; c++) {
                if (this.inside(c, r) ? this.owner[this.point(c, r)] !== 0 : !edge) {
                    return false;
                }
            }
        }
        this.block({ left: this.x(left), right: this.x(right), top: this.y(top), bottom: this.y(bottom) }, 0);
        for (const [x, y, dx, dy] of part.pins) {
            const [[px, py], [wx, wy]] = [turn(x, y), turn(dx, dy)];
            this.pin(column + px, row + py, wx, wy, part);
        }
        const at = (x, y) => {
            const [px, py] = turn(x, y);
            return [this.x(column + px), this.y(row + py)];
        };
        const rectangle = (path, x0, y0, x1, y1, corner) => {
            const [[a, b], [c, d]] = [at(x0, y0), at(x1, y1)];
            path.roundRect(Math.min(a, c), Math.min(b, d), Math.abs(c - a), Math.abs(d - b), corner * this.pitch);
        };
        part.draw({
            box: (x0, y0, x1, y1, corner) => rectangle(this.outlines, x0, y0, x1, y1, corner),
            pad: (x0, y0, x1, y1) => rectangle(this.pads, x0, y0, x1, y1, .08),
            ring: (x, y, radius) => ring(this.outlines, ...at(x, y), radius * this.pitch),
            line: (...points) => points.forEach((p, i) => this.outlines[i === 0 ? "moveTo" : "lineTo"](...at(...p))),
        });
        if (part.name) {
            this.names[part.name] = (this.names[part.name] ?? (part.name === "U" ? 1 : 0)) + 1;
            // Beside the part, where no trace has to pass.
            const spot = [[Math.ceil(left), Math.ceil(top) - 1], [Math.floor(right) - 1, Math.ceil(top) - 1], [Math.ceil(left) - 2, Math.ceil(top)], [Math.floor(right) + 1, Math.ceil(top)], [Math.ceil(left), Math.floor(bottom) + 1]]
                .find(([c, r]) => [c, c + 1].every(x => this.inside(x, r) && this.owner[this.point(x, r)] === 0));
            if (spot) {
                [0, 1].forEach(x => this.owner[this.point(spot[0] + x, spot[1])] = BLOCKED);
                this.labels.push([part.name === "ANT" ? "ANT" : part.name + this.names[part.name], this.x(spot[0]) - this.pitch * .3, this.y(spot[1]) + 3]);
            }
        }
        return true;
    }

    /** The shortest way between two points for a net that is free, with few bends. */
    route(start, way, goal, ids) {
        const { columns, owner, cost } = this;
        const [goalColumn, goalRow] = [goal % columns, Math.floor(goal / columns)];
        const left = i => {
            const [a, b] = [Math.abs(i % columns - goalColumn), Math.abs(Math.floor(i / columns) - goalRow)];
            return 10 * Math.max(a, b) + 4 * Math.min(a, b);
        };
        const free = i => owner[i] === 0 || ids.includes(owner[i]);
        cost.fill(0x7fffffff);
        const first = left(start);
        const limit = first * 2 + 500;
        // The estimate never falls along a way, so a row of buckets does for the queue.
        const queue = [[start]];
        cost[start] = 0;
        this.from[start] = -1;
        this.way[start] = way;
        for (let bucket = 0; bucket < queue.length; bucket++) {
            for (const i of queue[bucket] ?? []) {
                if (i === goal) {
                    return this.trail(goal);
                }
                if (cost[i] + left(i) - first !== bucket) {
                    continue;
                }
                const [column, row] = [i % columns, Math.floor(i / columns)];
                for (const turn of [0, -1, 1]) {
                    const next = this.way[i] + turn + 8 & 7;
                    const [dx, dy] = WAYS[next];
                    if (!this.inside(column + dx, row + dy)) {
                        continue;
                    }
                    const to = this.point(column + dx, row + dy);
                    // Two diagonals of one square would cross.
                    const [a, b] = [owner[i + dx], owner[i + dy * columns]];
                    if (!free(to) || (next & 1) === 1 && a > 0 && a === b && !ids.includes(a)) {
                        continue;
                    }
                    const sum = cost[i] + ((next & 1) === 1 ? 14 : 10) + (turn === 0 ? 0 : 9);
                    if (sum < cost[to] && sum + left(to) - first <= limit) {
                        cost[to] = sum;
                        this.from[to] = i;
                        this.way[to] = next;
                        (queue[sum + left(to) - first] ??= []).push(to);
                    }
                }
            }
        }
        return null;
    }

    trail(goal) {
        const trail = [];
        for (let i = goal; i >= 0; i = this.from[i]) {
            trail.push(i);
        }
        return trail.reverse();
    }

    /** Connects two pins, or a pin with a via when there is no other. */
    connect(pin, other) {
        const start = this.point(pin.column, pin.row);
        const way = wayOf(pin.dx, pin.dy);
        if (other) {
            const trail = this.route(start, way, this.point(other.column, other.row), [pin.id, other.id]);
            if (trail) {
                this.draw(trail, pin, other);
                return true;
            }
            return false;
        }
        for (let attempt = 0; attempt < 5; attempt++) {
            const [ahead, aside] = [2 + Math.floor(this.random() * 7), Math.floor(this.random() * 7) - 3];
            const [column, row] = [pin.column + pin.dx * ahead + pin.dy * aside, pin.row + pin.dy * ahead + pin.dx * aside];
            const goal = this.inside(column, row) ? this.point(column, row) : -1;
            if (goal >= 0 && this.owner[goal] === 0) {
                const trail = this.route(start, way, goal, [pin.id]);
                if (trail && trail.length < 16) {
                    this.draw(trail, pin, null);
                    return true;
                }
            }
        }
        return false;
    }

    draw(trail, pin, other) {
        const spot = i => [this.x(i % this.columns), this.y(Math.floor(i / this.columns))];
        trail.forEach(i => this.owner[i] = pin.id);
        this.traces.moveTo(...(pin.start ?? spot(trail[0])));
        // Only the bends, so that the line has no seams.
        trail.forEach((point, i) => {
            if (i === 0 || i === trail.length - 1 || point - trail[i - 1] !== trail[i + 1] - point) {
                this.traces.lineTo(...spot(point));
            }
        });
        if (other?.start) {
            this.traces.lineTo(...other.start);
        } else if (!other) {
            ring(this.outlines, ...spot(trail.at(-1)), this.pitch * .2);
        }
    }
}

function ring(path, x, y, radius) {
    path.moveTo(x + radius, y);
    path.arc(x, y, radius, 0, 7);
}

/** The chip on the page that the traces come from, with its legs or pads. */
function findChip() {
    const chip = [...document.querySelectorAll("main > chip-package, body > chip-package, section.title chip-die, .reader aside chip-die")].find(c => c.clientWidth > 120);
    if (!chip) {
        return null;
    }
    const box = chip.getBoundingClientRect();
    const [x, y] = [box.left + box.width / 2, box.top + box.height / 2];
    // The measures of the pictures in chips.js: 24 legs on 1.5 of 2.04, or 22 pads, each a 22.5th of the side.
    if (chip.localName === "chip-package") {
        const pitch = box.width / 2.04 * 1.5 / 24;
        return { chip, box, x, y, pitch, shift: .5, offsets: range(24, i => i - 12), reach: 16, edge: box.width / 2.04 };
    }
    const wide = box.width / 22.5;
    const parts = Math.max(Math.round(wide / PITCH), 1);
    const shift = parts % 2 / 2;
    return { chip, box, x, y, pitch: wide / parts, shift, offsets: range(22, i => (i - 10.5) * parts - shift), reach: Math.ceil(box.width / 2 / (wide / parts) - shift), edge: box.width / 2 };
}

// Nothing runs behind what people read.
const CONTENT = "main :is(h1, h2, h3, p, form, nav, li, th, td, dl, details, pre, .button, .banner, .facts, .drop, .card, .turn, .back, article.text, load-chart), .glass";
/** Between scrolling text and the edge of the board beside it, in pixels. */
const MARGIN = 14;
const later = () => new Promise(done => setTimeout(done));

/** Where the board of the page lies as the page stands now, and what it has to leave free. */
function survey(width, height) {
    const found = findChip();
    const bar = document.querySelector(".bar")?.offsetHeight ?? 0;
    const holder = found?.chip.parentElement.closest("section.title") ?? found?.chip;
    // With a chip that scrolls away the board ends below it and goes with it.
    const moves = Boolean(found) && !found.chip.closest(".reader aside") && found.chip.parentElement !== document.body && getComputedStyle(found.chip).position !== "sticky";
    const inset = width > 700 ? 14 : 6;
    const area = { left: inset, right: width - inset, top: bar + inset - (moves ? scrollY : 0), bottom: moves ? holder.getBoundingClientRect().bottom + 28 : height - inset };
    const pitch = found?.pitch ?? PITCH;

    // Text that scrolls over a board that stays passes every height, so all of its column is left free. What remains are the pieces.
    const scrolls = !moves && document.documentElement.scrollHeight > innerHeight + 1;
    const boxes = [];
    const columns = [];
    for (const element of document.querySelectorAll(CONTENT)) {
        const { left, right, top, bottom } = element.getBoundingClientRect();
        if (right > left && scrolls && !element.closest("aside")) {
            columns.push({ left: left - MARGIN, right: right + MARGIN });
        } else if (right > left && bottom > area.top && top < area.bottom) {
            boxes.push({ left, right, top, bottom });
        }
    }
    const pieces = [];
    let from = area.left;
    for (const { left, right } of [...columns.sort((a, b) => a.left - b.left), { left: area.right, right: area.right }]) {
        if (left - from >= pitch * 3) {
            pieces.push({ left: from, right: left });
        } else if (left > from) {
            columns.push({ left: from, right: left });
        }
        from = Math.max(from, right);
    }

    const down = moves ? scrollY : 0;
    const rounded = [area, found?.box ?? area, ...boxes].map(b => [b.left, b.right, b.top + down, b.bottom + down].map(Math.round));
    return { found, area, pitch, boxes, columns, pieces, key: JSON.stringify([width, height, rounded, pieces]) };
}

/** Plans the board; null when it was overtaken by another. */
async function plan({ found, area, pitch, boxes, columns: strips, pieces, key }, overtaken) {
    const board = new Board(area, pitch, found ? { x: found.x + found.shift * pitch, y: found.y + found.shift * pitch } : { x: area.left + pitch, y: area.top + pitch });
    Object.assign(board, { key, chip: found?.chip, top: found?.box.top });
    const { columns, rows, random } = board;
    if (columns < 12 || rows < 12 || pieces.length === 0) {
        return board;
    }
    boxes.forEach(box => board.block(box, .35));
    strips.forEach(({ left, right }) => board.block({ left, right, top: -Infinity, bottom: Infinity }, .35));

    const legs = [];
    if (found) {
        board.block(found.box, 0);
        const [cx, cy] = [Math.round((found.x + found.shift * pitch - board.x0) / pitch), Math.round((found.y + found.shift * pitch - board.y0) / pitch)];
        const before = board.pins.length;
        for (const offset of found.offsets) {
            const along = offset * pitch + found.shift * pitch;
            for (const [dx, dy] of [[1, 0], [-1, 0], [0, 1], [0, -1]]) {
                // The grid is half a step off the middle of the chip, so the near side is one step further.
                const out = dx + dy > 0 ? found.reach : -found.reach - (found.shift > 0 ? 1 : 0);
                const [column, row] = dx !== 0 ? [cx + out, cy + offset] : [cx + offset, cy + out];
                if (board.inside(column, row)) {
                    board.owner[board.point(column, row)] = 0;
                    board.pin(column, row, dx, dy, found.chip, dx !== 0 ? [found.x + dx * found.edge, found.y + along] : [found.x + along, found.y + dy * found.edge]);
                }
            }
        }
        legs.push(...board.pins.slice(before));
    }

    for (const piece of pieces) {
        const [left, right] = [Math.ceil((piece.left - board.x0) / pitch + 1.6), Math.floor((piece.right - board.x0) / pitch - 1.6)];
        const [top, bottom] = [Math.ceil((area.top - board.y0) / pitch + 1.6), Math.floor((area.bottom - board.y0) / pitch - 1.6)];
        [left, right].forEach(column => [top, bottom].forEach(row => board.place(PARTS.hole(), column, row, 0, true)));
    }
    // Along the edges first: turned so that the pins look inwards.
    const fingers = Math.min(Math.max(Math.round(columns * .26), 8), 34);
    const fits = (column, n) => pieces.some(({ left, right }) => board.x(column - 1) >= left && board.x(column + n) <= right);
    [fingers, Math.round(fingers * .6)].some(n => range(Math.floor(columns / 4), i => i * 4 + 4).some(column => fits(column, n) && board.place(PARTS.fingers(n), column, rows - 1, 3, true)));
    const side = Math.min(Math.round(rows * .22), 12);
    for (const [at, n] of [[.3, side], [.62, Math.round(side * .7)]]) {
        board.place(PARTS.header(Math.max(n, 4)), 0, Math.round(rows * at), 0, true);
    }
    for (const at of [.8, .24, .55]) {
        board.place(PARTS.socket(), columns - 1, Math.round(rows * at) + 5, 2, true);
    }
    if (found) {
        board.labels.push(["U1", found.box.left + found.box.width * .03, found.box.top + found.box.height * .035]);
    }
    // The bigger parts find no room any more once the small ones lie about.
    const open = board.owner.reduce((sum, owner) => sum + (owner === 0 ? 1 : 0), 0);
    const wanted = [["antenna", 1], ["ic", open / 420], ["can", open / 700], ["crystal", open / 1100], ["chip", open / 130]];
    for (const [name, count] of wanted) {
        for (let placed = 0, tries = 0; placed < Math.ceil(count) && tries < 90; tries++) {
            const part = PARTS[name](name === "ic" ? 4 + Math.floor(random() * 5) : 0);
            const turns = name === "antenna" ? 0 : Math.floor(random() * 4);
            placed += board.place(part, Math.floor(random() * columns), Math.floor(random() * rows), turns) ? 1 : 0;
        }
    }

    const middle = found ?? { x: (area.left + area.right) / 2, y: (area.top + area.bottom) / 2 };
    const angle = pin => Math.atan2(pin.y - middle.y, pin.x - middle.x);
    const apart = (a, b) => Math.abs((a - b + Math.PI * 3) % (Math.PI * 2) - Math.PI);
    const byAngle = (a, b) => angle(a) - angle(b);
    const pieceOf = ({ x }) => pieces.findIndex(piece => x >= piece.left && x <= piece.right);
    const home = found ? pieceOf(found) : -1;
    const others = board.pins.filter(pin => !legs.includes(pin));
    const nets = [];
    if (found) {
        // Each pin takes the leg that looks its way; in the order of their angles the traces need not cross.
        const sinks = others.filter(pin => pieceOf(pin) === home && (pin.x - middle.x) * pin.dx + (pin.y - middle.y) * pin.dy < 0);
        const left = new Set(legs);
        for (const pin of sinks) {
            const leg = [...left].reduce((best, l) => best === null || apart(angle(l), angle(pin)) < apart(angle(best), angle(pin)) ? l : best, null);
            left.delete(leg);
        }
        const taken = legs.filter(leg => !left.has(leg)).sort(byAngle);
        const ends = sinks.slice(0, taken.length).sort(byAngle);
        const score = shift => ends.reduce((sum, end, i) => sum + apart(angle(end), angle(taken[(i + shift) % taken.length])), 0);
        const shift = range(taken.length, i => i).reduce((best, i) => score(i) < score(best) ? i : best, 0);
        nets.push(...ends.map((end, i) => [taken[(i + shift) % taken.length], end]));
    }
    // The rest takes its nearest neighbour.
    const alone = others.filter(pin => !found || pieceOf(pin) !== home);
    const lonely = new Set(alone);
    for (const pin of alone) {
        const near = [...lonely].filter(o => o.part !== pin.part && pieceOf(o) === pieceOf(pin)).sort((a, b) => Math.hypot(a.x - pin.x, a.y - pin.y) - Math.hypot(b.x - pin.x, b.y - pin.y))[0];
        if (lonely.has(pin) && near) {
            nets.push([pin, near]);
            lonely.delete(pin);
            lonely.delete(near);
        }
    }
    nets.sort(([a, b], [c, d]) => Math.hypot(a.x - b.x, a.y - b.y) - Math.hypot(c.x - d.x, c.y - d.y));

    const done = new Set();
    let until = performance.now() + 12;
    const rest = async () => {
        if (performance.now() > until) {
            await later();
            until = performance.now() + 12;
        }
        return overtaken();
    };
    for (const [pin, other] of nets) {
        if (await rest()) {
            return null;
        }
        if (board.connect(pin, other)) {
            done.add(pin).add(other);
        }
    }
    for (const pin of board.pins) {
        if (!done.has(pin) && await rest()) {
            return null;
        }
        if (!done.has(pin)) {
            board.connect(pin, null);
        }
    }
    pieces.forEach(({ left, right }) => board.outlines.roundRect(left, area.top, right - left, area.bottom - area.top, 10));
    return board;
}

let light = { x: -1000, y: 0 };

customElements.define("chip-board", class extends HTMLElement {
    constructor() {
        super();
        this.canvas = document.createElement("canvas");
        Object.assign(this.canvas.style, { display: "block", width: "100%", height: "100%" });
        this.attachShadow({ mode: "open" }).append(this.canvas);
        this.target = this.canvas.getContext("2d");
        this.resized = new ResizeObserver(() => this.prepare());
        this.lit = event => {
            light = event.detail;
            this.paint();
        };
    }

    connectedCallback() {
        this.resized.observe(this);
        document.addEventListener("light", this.lit);
    }

    disconnectedCallback() {
        this.resized.disconnect();
        document.removeEventListener("light", this.lit);
    }

    /** Waits until the page has its final shape, then plans; a newer call replaces an older one. */
    async prepare() {
        const turn = this.turn = (this.turn ?? 0) + 1;
        const overtaken = () => turn !== this.turn || !this.isConnected;
        await document.fonts.ready;
        await new Promise(requestAnimationFrame);
        if (overtaken() || this.clientWidth === 0) {
            return;
        }
        // Text that grows, as a description that is opened, can end up on a trace.
        const main = document.querySelector("main");
        if (main !== this.main) {
            this.main && this.resized.unobserve(this.main);
            this.main = main;
            main && this.resized.observe(main);
        }
        const ground = survey(this.clientWidth, this.clientHeight);
        if (this.board?.key === ground.key && this.board.chip === ground.found?.chip) {
            return;
        }
        const board = await plan(ground, overtaken);
        if (board && !overtaken()) {
            if (!this.board && !matchMedia("(prefers-reduced-motion: reduce)").matches) {
                this.canvas.animate([{ opacity: 0 }, { opacity: 1 }], 900);
            }
            const sharp = Math.min(devicePixelRatio, 2);
            this.canvas.width = Math.round(this.clientWidth * sharp);
            this.canvas.height = Math.round(this.clientHeight * sharp);
            Object.assign(this, { board, sharp });
            this.paint();
        }
    }

    paint() {
        const { board, target, canvas, sharp } = this;
        if (!board || canvas.width === 0 || this.clientWidth === 0) {
            return;
        }
        // The board goes where its chip goes.
        const down = board.chip?.isConnected ? board.chip.getBoundingClientRect().top - board.top : 0;
        target.setTransform(1, 0, 0, 1, 0, 0);
        target.clearRect(0, 0, canvas.width, canvas.height);
        target.setTransform(sharp, 0, 0, sharp, 0, down * sharp);
        const shine = (near, far) => {
            const gradient = target.createRadialGradient(light.x, light.y - down, 0, light.x, light.y - down, 460);
            gradient.addColorStop(0, `rgb(226 186 118 / ${near})`);
            gradient.addColorStop(.45, `rgb(170 160 150 / ${far + (near - far) * .3})`);
            gradient.addColorStop(1, `rgb(150 156 178 / ${far})`);
            return gradient;
        };
        target.lineJoin = "round";
        target.lineWidth = 1;
        target.strokeStyle = shine(.34, .13);
        target.stroke(board.traces);
        target.strokeStyle = shine(.38, .17);
        target.stroke(board.outlines);
        target.fillStyle = shine(.38, .15);
        target.fill(board.pads);
        target.font = "500 9px Mona, sans-serif";
        for (const [text, x, y] of board.labels) {
            target.fillText(text, x, y);
        }
    }
});

// Blazor has changed the page without loading it.
Blazor.addEventListener("enhancedload", () => document.querySelector("chip-board")?.prepare());
