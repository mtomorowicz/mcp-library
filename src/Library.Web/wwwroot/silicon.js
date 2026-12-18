// The pictures of the Silicon theme. A book is a chip: its chapters are the blocks, sized by their tokens. <chip-die> draws
// one book, <chip-package> the whole shelf as one processor with a core for each book. The colours are those of a diffraction grating and move with the light, which follows the pointer.
// Half the side of the processor's body, of the die in it and of a row of legs, and the legs in a row. The legs end at 1.
const [BODY, DIE, ROW, LEGS] = [.88, .7, .75, 24];

const VERTEX = `#version 300 es
layout(location = 0) in vec4 box;
layout(location = 1) in vec4 look;
uniform vec4 view;
out vec2 at, inside;
flat out vec2 size;
flat out vec4 kind;
void main() {
    vec2 corner = vec2(gl_VertexID & 1, gl_VertexID >> 1);
    at = box.xy + corner * box.zw;
    inside = corner * box.zw / view.w * 100.;
    size = box.zw / view.w * 100.;
    kind = look;
    gl_Position = vec4((at - view.xy) * view.z * vec2(1, -1), 0, 1);
}`;

const FRAGMENT = `#version 300 es
precision highp float;
in vec2 at, inside;
flat in vec2 size;
flat in vec4 kind;
uniform vec3 light;
out vec4 color;

const float BODY = ${BODY}, DIE = ${DIE}, ROW = ${ROW}, LEGS = ${LEGS}.;
const vec3 GOLD = vec3(.86, .66, .36);

float hash(vec2 p) {
    p = fract(p * vec2(.1031, .1030));
    p += dot(p, p.yx + 33.33);
    return fract((p.x + p.y) * p.y * 37.7);
}
// 1 on a line of the given width, 0 beside it, the mean where the lines are finer than the pixels.
float lines(float x, float width) {
    float blur = fwidth(x), d = abs(fract(x) - .5);
    float sharp = 1. - smoothstep(width * .5 - blur, width * .5 + blur, .5 - d);
    return mix(sharp, width, clamp(blur * 2.2 - .6, 0., 1.));
}
float noise(vec2 cell, vec2 raw) {
    vec2 blur = fwidth(raw);
    return mix(hash(cell), .5, clamp(max(blur.x, blur.y) * 1.6 - .5, 0., 1.));
}
float smoothly(vec2 p) {
    vec2 i = floor(p), f = fract(p);
    f = f * f * (3. - 2. * f);
    return mix(mix(hash(i), hash(i + vec2(1, 0)), f.x), mix(hash(i + vec2(0, 1)), hash(i + 1.), f.x), f.y);
}
vec3 spectrum(float x) {
    vec3 d = 3.6 * (x - vec3(.78, .5, .22));
    return max(1. - d * d, 0.);
}
// Light of wavelength w leaves a grating of pitch d where n * w = d * (sine in + sine out).
vec3 grating(vec2 halfway, vec2 along, float pitch) {
    float path = abs(dot(halfway, along)) * pitch;
    vec3 sum = vec3(0);
    for (float n = 1.; n < 5.; n++)
        sum += spectrum((path / n - .4) / .3) / sqrt(n);
    return sum;
}
// How far p lies outside a square with rounded corners; negative inside.
float square(vec2 p, float side, float corner) {
    vec2 d = abs(p) - side + corner;
    return length(max(d, 0.)) + min(max(d.x, d.y), 0.) - corner;
}
// The traces leave the die close together and reach the legs further apart; the half width of the bundle, v from the middle.
float fan(float v) { return mix(DIE * .88, ROW, clamp((v - DIE - .045) / .075, 0., 1.)); }
// The body of the processor: traces run from the die to the legs, some end in a via.
vec4 body(float falloff, float mirror) {
    float px = fwidth(at.x), outside = square(at, BODY, .035), a = 1. - smoothstep(-px, 0., outside);
    bool wide = abs(at.x) > abs(at.y);
    float v = wide ? abs(at.x) : abs(at.y), u = wide ? at.y : at.x;
    float k = u / fan(v) * LEGS * .5, index = floor(k), chance = hash(vec2(index, wide ? sign(at.x) : 3. + sign(at.y)));
    float end = chance > .62 ? DIE + .035 + (chance - .62) * .3 : 2.;
    float within = step(abs(k), LEGS * .5);
    float copper = lines(k + .5, .34) * within * (1. - smoothstep(end - px, end, v));
    float via = within * (1. - smoothstep(.011 - px, .011 + px, length(vec2(u - (index + .5) / (LEGS * .5) * fan(end), v - end))));
    vec3 c = vec3(.068, .082, .088) * (.75 + .7 * falloff) + mirror * vec3(.07, .075, .08);
    c = mix(c, vec3(.3, .26, .17) * (.3 + .8 * falloff) + mirror * .25 * GOLD, copper * .8);
    c = mix(c, GOLD * (.35 + .6 * falloff), via);
    // The triangle that marks the first pin.
    vec2 corner = vec2(at.x + BODY - .045, BODY - .045 - at.y);
    float mark = min(min(corner.x, corner.y), (.085 - corner.x - corner.y) * .707);
    c = mix(c, GOLD * (.45 + .7 * falloff) + mirror * .4, smoothstep(-px, px, mark));
    // The die stands in a bead of dark glue, and the edge of the body catches the light.
    c *= mix(.18, 1., smoothstep(.0, .035, square(at, DIE, .01)));
    // 0. and not 0: Direct3D has sign() return an integer and then finds the constructor ambiguous.
    vec2 normal = wide ? vec2(sign(at.x), 0.) : vec2(0., sign(at.y));
    float toLight = max(dot(normal, normalize(light.xy - at + .001)), 0.);
    c += smoothstep(-.016, -.004, outside) * (.07 + .3 * toLight * falloff);
    return vec4(c * a, a);
}
vec4 leg(float falloff, float mirror) {
    vec2 share = inside / size;
    bool wide = abs(at.x) > abs(at.y);
    float across = wide ? share.y : share.x, v = wide ? abs(at.x) : abs(at.y);
    float bend = (v - BODY) / (1. - BODY);
    // Flat at the body, steep in the middle, flat again at the foot.
    float slope = smoothstep(.28, .36, bend) * (1. - smoothstep(.6, .68, bend));
    float shine = (1. - .75 * pow(abs(across * 2. - 1.), 3.)) * mix(1., .62, slope);
    return vec4(GOLD * shine * (.22 + .72 * falloff) + mirror * shine * vec3(.7, .62, .48), 1);
}
vec4 capacitor(float falloff, float mirror) {
    vec2 share = inside / size;
    float along = size.x > size.y ? share.x : share.y, across = size.x > size.y ? share.y : share.x;
    vec3 c = along < .27 || along > .73 ? vec3(.62, .62, .64) : vec3(.3, .22, .15);
    return vec4(c * (.3 + .7 * falloff) * (1. - .5 * pow(abs(across * 2. - 1.), 2.)) + mirror * .3, 1);
}
void main() {
    vec3 L = normalize(light - vec3(at, 0)), V = normalize(vec3(-at * .55, 2.4));
    vec2 H = L.xy + V.xy;
    float mirror = exp(-dot(H, H) * 5.), falloff = .35 + .65 * exp(-dot(light.xy - at, light.xy - at) * .55);
    if (kind.x > 2.5) {
        color = kind.x < 3.5 ? body(falloff, mirror) : kind.x < 4.5 ? leg(falloff, mirror) : capacitor(falloff, mirror);
        return;
    }
    float seed = kind.y, tone = fract(seed * 7.13), lit = kind.z;
    vec2 q = inside, along = vec2(1, 0);
    float m, pitch = 1.42 + tone * .34, gain = 1.;
    if (kind.x > 1.5) { // a bond pad
        m = .9; gain = .25; tone = .02;
    } else if (kind.x < .5) { // streets, power rails
        m = .25 + .35 * lines(q.x * .9, .4) * lines(q.y * .9, .4); gain = .25;
    } else if (seed < .34) { // memory: banks of cells with sense amplifiers between
        vec2 bank = vec2(9.5, 6.5) / (1. + floor(tone * 2.)), b = q / bank, f = fract(b);
        float gap = lines(b.x + .5, .07) + lines(b.y + .5, .1) + lines(b.x, .035);
        m = .35 + .5 * lines(q.x * 1.6, .5) * lines(q.y * 2.4, .6) + .12 * noise(floor(b), b);
        m *= 1. - .75 * clamp(gap, 0., 1.);
        pitch += .05 * hash(floor(b) + seed); along = vec2(0, 1);
    } else if (seed < .7) { // logic: rows of standard cells
        float row = floor(q.y * 1.7), shift = hash(vec2(row, seed * 91.)) * 9.;
        vec2 raw = vec2(q.x * (1.4 + hash(vec2(row, 3.)) * 1.8) + shift, q.y * 1.7);
        float cell = noise(floor(raw), raw), dense = .25 + .5 * smoothly(q / vec2(6., 2.) + seed * 50.);
        m = .12 + (.35 + .75 * dense) * (.25 + .75 * cell * cell); m *= 1. - .55 * lines(q.y * 1.7, .24);
        gain = .7 + .5 * dense; pitch += .1 * dense;
    } else { // data path: bit slices crossed by buses
        m = .3 + .5 * lines(q.x * 1.3, .45) + .2 * noise(floor(q * vec2(1.3, .22)), q * vec2(1.3, .22));
        float bus = lines(q.y * .15 + seed * 5., .16); m = mix(m, .75, bus);
        along = mix(vec2(1, 0), vec2(0, 1), step(.5, bus));
    }
    // The guard ring of the block.
    vec2 toEdge = min(q, size - q); float ring = min(toEdge.x, toEdge.y), px = fwidth(q.x);
    if (kind.x > .5 && kind.x < 1.5) m *= mix(.35, 1., smoothstep(.45 - px * .5, .45 + px * .5, ring));
    vec3 film = .56 + .4 * cos(6.283 * (vec3(.0, .1, .24) + tone * vec3(.5, .62, .78)));
    film = mix(vec3(dot(film, vec3(.3, .59, .11))), film, .6);
    vec3 c = film * m * (.2 + .62 * falloff);
    vec3 sheen = grating(H, along, pitch) + .5 * grating(H, along.yx, pitch * 1.1);
    c += sheen * (.12 + m) * gain * falloff * 1.05 + mirror * (.2 + .7 * m) * vec3(1., .95, .88) * .75;
    if (kind.w > .5) c = vec3(dot(c, vec3(.3, .59, .11))) * .22 + .03; // nothing printed here
    c = mix(vec3(dot(c, vec3(.3, .59, .11))) * .3, c, lit);
    c = 1. - exp(-c * 1.55);
    color = vec4(c, 1);
}`;

const FLOATS = 8;
const calm = matchMedia("(prefers-reduced-motion: reduce)");

let shared, losses = 0;
/** One WebGL context for every picture, because a browser allows only a few; each picture copies its result. */
function painter() {
    if (shared) {
        return shared;
    }
    const canvas = document.createElement("canvas");
    const gl = canvas.getContext("webgl2", { antialias: true });
    if (!gl) {
        return shared = flat;
    }
    const program = gl.createProgram();
    for (const [type, source] of [[gl.VERTEX_SHADER, VERTEX], [gl.FRAGMENT_SHADER, FRAGMENT]]) {
        const shader = gl.createShader(type);
        gl.shaderSource(shader, source);
        gl.compileShader(shader);
        gl.attachShader(program, shader);
    }
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS)) {
        console.warn("The chips are drawn without their colours:", gl.getProgramInfoLog(program));
        return shared = flat;
    }
    gl.useProgram(program);
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
    for (const index of [0, 1]) {
        gl.enableVertexAttribArray(index);
        gl.vertexAttribPointer(index, 4, gl.FLOAT, false, FLOATS * 4, index * 16);
        gl.vertexAttribDivisor(index, 1);
    }
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    canvas.addEventListener("webglcontextlost", () => {
        // Once may be the driver starting again; a shader that it cannot run loses the context every time.
        shared = ++losses > 1 ? flat : null;
        redraw();
    });
    const [viewAt, lightAt] = ["view", "light"].map(name => gl.getUniformLocation(program, name));
    return shared = (target, data, view, at) => {
        const { width, height } = target.canvas;
        if (canvas.width < width || canvas.height < height) {
            canvas.width = Math.max(canvas.width, width);
            canvas.height = Math.max(canvas.height, height);
        }
        gl.viewport(0, canvas.height - height, width, height);
        gl.clearColor(0, 0, 0, 0);
        gl.clear(gl.COLOR_BUFFER_BIT);
        gl.uniform4fv(viewAt, view);
        gl.uniform3fv(lightAt, at);
        gl.bufferData(gl.ARRAY_BUFFER, data, gl.DYNAMIC_DRAW);
        gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, 4, data.length / FLOATS);
        target.clearRect(0, 0, width, height);
        target.drawImage(canvas, 0, 0, width, height, 0, 0, width, height);
    };
}

/** The same plan in plain colours, for a browser without WebGL 2. */
function flat(target, data, [x, y, zoom]) {
    const { width, height } = target.canvas;
    target.clearRect(0, 0, width, height);
    target.save();
    target.scale(width / 2, height / 2);
    target.translate(1, 1);
    target.scale(zoom, zoom);
    target.translate(-x, -y);
    for (let i = 0; i < data.length; i += FLOATS) {
        const [left, top, w, h, kind, seed, lit, blank] = data.subarray(i, i + FLOATS);
        target.fillStyle = kind === 1 && !blank ? `hsl(${seed * 360} ${lit * 45}% ${14 + lit * 34}%)` : ["#292930", "#292930", "#8d8778", "#16191b", "#a98a55", "#77695a"][kind];
        target.fillRect(left, top, w, h);
    }
    target.restore();
}

/** Between 0 and 1, the same for the same text every time. */
function seedOf(text) {
    let hash = 2166136261;
    for (let i = 0; i < text.length; i++) {
        hash = Math.imul(hash ^ text.charCodeAt(i), 16777619);
    }
    hash = Math.imul(hash ^ hash >>> 16, 0x85ebca6b);
    hash = Math.imul(hash ^ hash >>> 13, 0xc2b2ae35);
    return ((hash ^ hash >>> 16) >>> 0) / 4294967296;
}

/** A squarified treemap: rows of blocks along the shorter side, each row as long as that keeps its blocks closer to squares. */
function plan(chapters) {
    let [x, y, w, h] = [.055, .055, .89, .89];
    const least = chapters.reduce((sum, c) => sum + c[1], 0) * .012 || 1;
    const total = chapters.reduce((sum, c) => sum + Math.max(c[1], least), 0);
    let items = chapters.map(([ordinal, tokens, searched]) => ({ ordinal, searched, area: Math.max(tokens, least) * w * h / total }));
    items.sort((a, b) => b.area - a.area);
    const blocks = [];
    while (items.length > 0) {
        const side = Math.min(w, h);
        let [count, sum, worst] = [0, 0, Infinity];
        for (const item of items) {
            const next = sum + item.area;
            // The largest of the row is the first, the smallest the last.
            const ratio = Math.max(side * side * items[0].area / (next * next), next * next / (side * side * item.area));
            if (ratio > worst) {
                break;
            }
            [count, sum, worst] = [count + 1, next, ratio];
        }
        const thick = sum / side;
        let along = 0;
        for (const item of items.slice(0, count)) {
            const length = item.area / thick;
            blocks.push(w >= h ? { ...item, x, y: y + along, w: thick, h: length } : { ...item, x: x + along, y, w: length, h: thick });
            along += length;
        }
        if (w >= h) {
            [x, w] = [x + thick, w - thick];
        } else {
            [y, h] = [y + thick, h - thick];
        }
        items = items.slice(count);
    }
    return blocks;
}

/** Adds the rectangles of a chip: for each its box, kind, seed, how brightly it is lit, and whether the place is empty. */
function addDie(out, book, x, y, width, height, { lit = () => 1, pads = false, blank = 0 } = {}) {
    const push = (left, top, w, h, kind, seed, light) => out.push(x + left * width, y + top * height, w * width, h * height, kind, seed, light, blank);
    push(0, 0, 1, 1, 0, seedOf(book.book), lit(null));
    for (let i = 0; pads && i < 22; i++) {
        const along = (i + .75) / 22.5 - .011;
        for (const [left, top] of [[along, .012], [along, .966], [.012, along], [.966, along]]) {
            push(left, top, .022, .022, 2, 0, lit(null));
        }
    }
    for (const block of book.blocks) {
        push(block.x + .003, block.y + .003, block.w - .006, block.h - .006, block.searched ? 1 : 0, seedOf(book.book + block.ordinal), lit(block.ordinal));
    }
}

const book = (name, chapters) => ({ book: name, blocks: plan(chapters) });
const EMPTY = book("empty", [[1, 5, 1], [2, 4, 1], [3, 3, 1], [4, 2, 1], [5, 1, 0]]);

let loading;
/** The chapters of every book, in the order of the shelf. */
function shelf() {
    return loading ??= fetch("/api/dies")
        .then(response => response.ok ? response.json() : [])
        .catch(() => [])
        .then(list => list.map(b => book(b.book, b.chapters)));
}

/** What the sign-in page shows: as many chips as look good, and nothing of what is on the shelf. */
function pattern() {
    return Array.from({ length: 36 }, (_, i) => book(`pattern ${i}`, Array.from({ length: 6 + Math.floor(seedOf(`count ${i}`) * 16) }, (_, c) => [c, 1 + 9 * seedOf(`${i}/${c}`) ** 2, 1])));
}

// The light is a point of the window. It starts outside and comes in, and from then on follows the pointer.
const light = { x: calm.matches ? innerWidth * .72 : -innerWidth * .3, y: innerHeight * .3 };
const aim = { x: innerWidth * .72, y: innerHeight * .3 };
const visible = new Set();
let frame = 0;

function redraw() {
    frame ||= requestAnimationFrame(() => {
        frame = 0;
        const [dx, dy] = [aim.x - light.x, aim.y - light.y];
        const speed = calm.matches || Math.hypot(dx, dy) < .5 ? 1 : .11;
        light.x += dx * speed;
        light.y += dy * speed;
        for (const chip of visible) {
            chip.paint();
        }
        // For the board behind the page.
        document.dispatchEvent(new CustomEvent("light", { detail: light }));
        if (speed < 1 && document.documentElement.dataset.theme === "silicon") {
            redraw();
        }
    });
}

function shine(x, y) {
    [aim.x, aim.y] = [x, y];
    redraw();
}

document.addEventListener("pointermove", event => {
    // Over the list the light goes to the chip of the chosen book instead.
    if (!event.target.closest?.(".books")) {
        shine(event.clientX, event.clientY);
    }
}, { passive: true });
addEventListener("scroll", redraw, { passive: true });

const inView = new IntersectionObserver(entries => {
    for (const { target, isIntersecting } of entries) {
        visible[isIntersecting ? "add" : "delete"](target);
    }
    redraw();
});
const resized = new ResizeObserver(entries => entries.forEach(entry => entry.target.measure()));

class Chip extends HTMLElement {
    static observedAttributes = ["data-book", "data-chapter"];

    constructor() {
        super();
        this.canvas = document.createElement("canvas");
        Object.assign(this.canvas.style, { display: "block", width: "100%", height: "100%" });
        // Blazor changes the page in place and would remove what it did not render; it leaves a shadow root alone.
        this.attachShadow({ mode: "open" }).append(this.canvas);
        this.target = this.canvas.getContext("2d");
    }

    connectedCallback() {
        resized.observe(this);
        inView.observe(this);
    }

    disconnectedCallback() {
        resized.unobserve(this);
        inView.unobserve(this);
        visible.delete(this);
    }

    attributeChangedCallback() {
        this.load();
    }

    measure() {
        const side = Math.round(this.clientWidth * Math.min(devicePixelRatio, 2));
        if (side !== this.canvas.width || !this.data) {
            this.canvas.width = this.canvas.height = side;
            this.load();
        }
    }

    /** Nothing is asked for while the theme does not show this element. */
    async load() {
        if (this.isConnected && this.clientWidth > 0) {
            await this.read();
            this.arrange();
        }
    }

    arrange() {
        const out = [];
        this.lay(out);
        this.data = new Float32Array(out);
        redraw();
    }

    paint() {
        if (this.data && this.canvas.width > 0) {
            const box = this.getBoundingClientRect();
            const scale = this.reach / box.width;
            let [x, y] = [(light.x - box.left - box.width / 2) * scale, (light.y - box.top - box.height / 2) * scale];
            const far = Math.max(Math.hypot(x, y) / (this.reach * .62), 1);
            painter()(this.target, this.data, [0, 0, 2 / this.reach, this.side], [x / far, y / far, this.reach * .44]);
        }
    }
}

customElements.define("chip-die", class extends Chip {
    reach = 1;
    side = 1;

    async read() {
        this.content = (await shelf()).find(b => b.book === this.dataset.book);
        if (this.dataset.named !== undefined && this.content) {
            this.name();
        }
    }

    lay(out) {
        const chapter = this.dataset.chapter ? Number(this.dataset.chapter) : null;
        const chosen = this.chosen ?? null;
        const lit = ordinal => chosen !== null && ordinal === chosen || chapter !== null && ordinal === chapter ? 1 : chapter !== null ? 0 : chosen === null ? 1 : .3;
        addDie(out, this.content ?? EMPTY, -.5, -.5, 1, 1, { lit, pads: this.clientWidth > 120, blank: this.content ? 0 : 1 });
    }

    /** The chapters of this page as links on their blocks. */
    name() {
        this.links?.remove();
        this.links = document.createElement("div");
        for (const link of document.querySelectorAll(".chapters a.title")) {
            const block = this.content.blocks.find(b => b.ordinal === ordinalOf(link));
            if (block) {
                const copy = document.createElement("a");
                copy.href = link.href;
                copy.tabIndex = -1;
                copy.part = "block";
                copy.dataset.chapter = block.ordinal;
                const name = document.createElement("span");
                name.part = block.w * block.h > .02 && block.w > .15 ? "name" : `name outside ${block.x > .5 ? "right" : "left"}`;
                name.textContent = link.textContent;
                copy.append(name);
                Object.assign(copy.style, { position: "absolute", left: `${block.x * 100}%`, top: `${block.y * 100}%`, width: `${block.w * 100}%`, height: `${block.h * 100}%` });
                this.links.append(copy);
            }
        }
        this.shadowRoot.append(this.links);
    }

    show(ordinal) {
        if (ordinal !== this.chosen) {
            this.chosen = ordinal;
            for (const link of this.links?.children ?? []) {
                link.part.toggle("chosen", Number(link.dataset.chapter) === ordinal);
                link.firstChild.part.toggle("shown", Number(link.dataset.chapter) === ordinal);
            }
            if (this.data) {
                this.arrange();
            }
        }
    }
});

customElements.define("chip-package", class extends Chip {
    reach = 2.04;

    constructor() {
        super();
        this.label = document.createElement("div");
        this.label.part = "label";
        this.frame = document.createElement("div");
        this.frame.part = "frame";
        this.label.hidden = this.frame.hidden = true;
        this.shadowRoot.append(this.frame, this.label);
        this.addEventListener("pointermove", event => this.point(event));
        this.addEventListener("pointerleave", () => this.tell(null));
        this.addEventListener("click", event => {
            const link = this.rows?.get(this.at(event)?.book);
            // The first tap of a finger shows the book, the second opens it.
            if (link && (event.pointerType === "mouse" || this.tapped === link)) {
                link.click();
            }
            this.tapped = link;
            this.point(event);
        });
    }

    async read() {
        this.books = this.dataset.pattern === undefined ? await shelf() : this.books ?? pattern();
        this.rows = this.dataset.pattern === undefined ? new Map([...document.querySelectorAll(".books a")].map(a => [slugOf(a), a])) : null;
        const count = Math.max(this.books.length, 4);
        this.columns = Math.ceil(Math.sqrt(count));
        this.rowCount = Math.ceil(count / this.columns);
        [this.side, this.tall] = [DIE * 2 / this.columns, DIE * 2 / this.rowCount];
        this.spots = Array.from({ length: this.columns * this.rowCount }, (_, i) => ({ x: i % this.columns * this.side - DIE, y: Math.floor(i / this.columns) * this.tall - DIE, content: this.books[i] }));
    }

    lay(out) {
        const gap = this.side * .05;
        const pitch = ROW * 2 / LEGS;
        for (let i = 0; i < LEGS; i++) {
            const [along, length] = [(i - LEGS / 2 + .24) * pitch, 1 - BODY + .02];
            for (const near of [-1, BODY - .02]) {
                out.push(along, near, pitch * .52, length, 4, 0, 1, 0, near, along, length, pitch * .52, 4, 0, 1, 0);
            }
        }
        out.push(-BODY, -BODY, BODY * 2, BODY * 2, 3, 0, 1, 0);
        for (const [x, y] of [[-1, -1], [1, -1], [1, 1]]) {
            for (const [dx, dy, w, h] of [[.818, .838, .062, .03], [.818, .79, .062, .03]]) {
                out.push(x * dx - w / 2, y * dy - h / 2, w, h, 5, 0, 1, 0);
            }
        }
        out.push(-DIE - .008, -DIE - .008, DIE * 2 + .016, DIE * 2 + .016, 0, .9, .25, 0);
        for (const { x, y, content } of this.spots) {
            const bright = !content ? 1 : this.rows && !this.rows.has(content.book) ? 0 : !this.chosen || this.chosen === content.book ? 1 : .42;
            addDie(out, content ?? EMPTY, x + gap / 2, y + gap / 2, this.side - gap, this.tall - gap, { lit: () => bright, blank: content ? 0 : 1 });
        }
    }

    at(event) {
        const box = this.getBoundingClientRect();
        const [x, y] = [((event.clientX - box.left) / box.width - .5) * this.reach, ((event.clientY - box.top) / box.height - .5) * this.reach];
        return this.spots?.find(s => x >= s.x && x < s.x + this.side && y >= s.y && y < s.y + this.tall)?.content;
    }

    point(event) {
        const found = this.at(event)?.book;
        const link = this.rows?.get(found);
        this.style.cursor = link ? "pointer" : "";
        this.tell(link ? found : null);
    }

    /** keys.js marks the row in the list and calls show. */
    tell(name) {
        if (this.rows && name !== (this.chosen ?? null)) {
            this.dispatchEvent(new CustomEvent("chip", { bubbles: true, detail: name }));
        }
    }

    /** @param {boolean} lead Whether the light goes there too. */
    show(name, lead) {
        const spot = name && this.spots?.find(s => s.content?.book === name);
        const row = this.rows?.get(name)?.closest("li");
        this.chosen = spot ? name : null;
        this.label.hidden = this.frame.hidden = !spot || !row;
        if (spot && row) {
            const box = this.getBoundingClientRect();
            const [left, top, side, tall] = [(spot.x / this.reach + .5) * box.width, (spot.y / this.reach + .5) * box.height, this.side / this.reach * box.width, this.tall / this.reach * box.height];
            this.label.replaceChildren(...[["title", "strong"], ["by", ".by"], ["count", ".peek small"]].map(([part, source]) => {
                const line = document.createElement("div");
                line.part = part;
                line.textContent = row.querySelector(source)?.textContent ?? "";
                return line;
            }));
            Object.assign(this.frame.style, { left: `${left}px`, top: `${top}px`, width: `${side}px`, height: `${tall}px` });
            const above = top > box.height / 2;
            Object.assign(this.label.style, {
                left: `${Math.min(Math.max(left + side / 2 - this.label.offsetWidth / 2, 0), box.width - this.label.offsetWidth)}px`,
                top: `${above ? top - this.label.offsetHeight - 12 : top + tall + 12}px`,
            });
            if (lead) {
                shine(box.left + left + side * .9, box.top + top + tall * .2);
            }
        }
        if (this.data) {
            this.arrange();
        }
    }
});

const parts = link => new URL(link.href).pathname.split("/");
const slugOf = link => parts(link)[2];
const ordinalOf = link => Number(parts(link)[3]);

// Blazor has changed the page without loading it: the books may have changed too.
Blazor.addEventListener("enhancedload", () => {
    loading = null;
    for (const chip of document.querySelectorAll("chip-die, chip-package")) {
        chip.load();
    }
});
