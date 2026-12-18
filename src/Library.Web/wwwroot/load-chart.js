// <load-chart data-source="…">: CPU and GPU utilisation of the last minutes, moving with the clock, with the stage of the running job behind it.
const SPAN = 180_000;
const POLL = 1_000;
// The right edge runs this far behind: the worker reads every two seconds, and its reading needs up to two more to get here.
const LAG = 4_500;
// After this long without a reading the line breaks instead of bridging the gap.
const GAP = 12_000;
const HEIGHT = 272, TOP = 22, BOTTOM = 26, LEFT = 44, RIGHT = 10;
const COLOURS = 8;

const svg = (name, attributes = {}, text) => {
    const element = document.createElementNS("http://www.w3.org/2000/svg", name);
    for (const [key, value] of Object.entries(attributes)) {
        element.setAttribute(key, value);
    }
    if (text !== undefined) {
        element.textContent = text;
    }
    return element;
};
const html = (name, className, text) => {
    const element = document.createElement(name);
    if (className) {
        element.className = className;
    }
    if (text !== undefined) {
        element.textContent = text;
    }
    return element;
};
const percent = value => value === null ? "–" : `${Math.round(value)} %`;
const gigabytes = megabytes => `${(megabytes / 1024).toFixed(megabytes < 102_400 ? 1 : 0)} GB`;
const y = value => TOP + (HEIGHT - TOP - BOTTOM) * (1 - value / 100);

/** Slopes of a curve that goes through every reading and never above or below two neighbours. */
function slopes(points) {
    const steps = points.slice(1).map((p, i) => (p.v - points[i].v) / (p.t - points[i].t));
    return points.map((_, i) => {
        const [before, after] = [steps[i - 1], steps[i]];
        if (before === undefined || after === undefined) {
            return before ?? after ?? 0;
        }
        return before * after <= 0 ? 0 : 2 * before * after / (before + after);
    });
}

class LoadChart extends HTMLElement {
    connectedCallback() {
        this.samples = [];
        this.offset = 0;
        this.series = [];
        this.pointer = null;
        this.still = matchMedia("(prefers-reduced-motion: reduce)");
        this.poll();
        this.timer = setInterval(() => document.hidden || this.poll(), POLL);
        this.resize = new ResizeObserver(() => this.plot && this.redraw());
        this.resize.observe(this);
    }

    disconnectedCallback() {
        clearInterval(this.timer);
        cancelAnimationFrame(this.frame);
        this.frame = undefined;
        this.resize.disconnect();
    }

    async poll() {
        if (this.polling) {
            return;
        }
        this.polling = true;
        try {
            const response = await fetch(`${this.dataset.source}?after=${this.samples.at(-1)?.at ?? 0}`);
            if (response.status === 401) {
                location.reload();
                return;
            }
            if (response.ok) {
                this.receive(await response.json());
            }
        } catch {
            // The next round tries again; meanwhile the chart fades.
        } finally {
            this.polling = false;
        }
        if (this.plot) {
            const latest = this.samples.at(-1).at;
            const old = this.now() - latest > GAP;
            this.classList.toggle("old", old);
            this.note.hidden = !old;
            this.note.textContent = old ? `No reading since ${new Date(latest - this.offset).toLocaleString()}.` : "";
        }
    }

    now() {
        return Date.now() + this.offset;
    }

    receive({ now, samples }) {
        this.offset = now - Date.now();
        this.samples.push(...samples);
        // The last one stays, however old: it says since when there is nothing new.
        while (this.samples.length > 1 && this.samples[0].at < now - SPAN - LAG - GAP) {
            this.samples.shift();
        }
        if (samples.length === 0) {
            return;
        }
        if (!this.plot) {
            this.build();
        }
        this.redraw();
        this.tick();
    }

    build() {
        this.plot = html("div", "plot");
        this.chart = svg("svg", { role: "img", "aria-label": "Utilisation of the CPU and the GPUs over the last three minutes. The current figures follow as text.", tabindex: "0" });
        this.readout = html("div", "readout");
        this.readout.hidden = true;
        this.plot.append(this.chart, this.readout);
        this.devices = html("dl", "devices");
        this.note = html("p", "hint");
        this.note.setAttribute("role", "status");
        this.note.hidden = true;
        this.table = html("details");
        this.table.append(html("summary", "", "Figures as a table"), html("div"));
        this.table.addEventListener("toggle", () => this.fillTable());
        this.replaceChildren(this.plot, this.devices, this.note, this.table);

        this.chart.addEventListener("pointermove", event => {
            this.pointer = event.clientX - this.chart.getBoundingClientRect().left;
            this.point();
        });
        this.chart.addEventListener("pointerleave", () => this.leave());
        this.chart.addEventListener("blur", () => this.leave());
        this.chart.addEventListener("keydown", event => {
            const step = { ArrowLeft: -1, ArrowRight: 1 }[event.key];
            if (step) {
                event.preventDefault();
                this.pointer = Math.min(Math.max((this.pointer ?? this.width - RIGHT) + step * 12, LEFT), this.width - RIGHT);
                this.point();
            }
        });
    }

    leave() {
        this.pointer = null;
        this.readout.hidden = true;
        this.cross.setAttribute("visibility", "hidden");
    }

    /** The CPU is always the first colour and a card keeps its own, whatever else is there. */
    entities() {
        const latest = this.samples.at(-1);
        const cpu = { name: "CPU", colour: 1, value: s => s.cpuPercent, used: latest.memoryUsedMb, total: latest.memoryTotalMb, kind: "memory" };
        const cards = latest.gpus.map(gpu => ({
            name: gpu.name.replace(/^NVIDIA (GeForce )?/, ""),
            colour: gpu.index + 2,
            value: s => s.gpus.find(g => g.uuid === gpu.uuid)?.utilisationPercent ?? null,
            used: gpu.memoryUsedMb, total: gpu.memoryTotalMb, kind: "GPU memory", celsius: gpu.temperatureC,
        }));
        return [cpu, ...cards];
    }

    redraw() {
        this.width = this.chart.getBoundingClientRect().width;
        this.scale = (this.width - LEFT - RIGHT) / SPAN;
        // Positions inside the moving group count from here, which keeps the numbers small.
        this.origin = this.samples[0].at;
        this.series = this.entities();
        const x = t => (t - this.origin) * this.scale;

        const frame = svg("g");
        for (const value of [0, 50, 100]) {
            frame.append(svg("line", { class: "grid", x1: LEFT, x2: this.width - RIGHT, y1: y(value), y2: y(value) }));
            frame.append(svg("text", { x: LEFT - 10, y: y(value) + 4, "text-anchor": "end" }, `${value} %`));
        }
        for (const [minutes, label] of [[3, this.width < 450 ? "3 min" : "3 min ago"], [2, "2 min"], [1, "1 min"], [0, "now"]]) {
            const at = this.width - RIGHT - minutes * 60_000 * this.scale;
            frame.append(svg("text", { x: at, y: HEIGHT - 6, "text-anchor": minutes === 3 ? "start" : minutes === 0 ? "end" : "middle" }, label));
        }

        const clip = svg("clipPath", { id: "load-clip" });
        clip.append(svg("rect", { x: LEFT, y: 0, width: Math.max(this.width - LEFT - RIGHT, 0), height: HEIGHT }));
        // For terminal.css, which fills the areas with dots. They are fixed to the readings, so they move with the line.
        const dots = svg("pattern", { id: "load-dots", width: 4, height: 4, patternUnits: "userSpaceOnUse" });
        dots.append(svg("rect", { width: 2.4, height: 2.4, fill: "#fff" }));
        const area = { x: 0, y: 0, width: x(this.samples.at(-1).at) + 1, height: HEIGHT };
        const mask = svg("mask", { id: "load-mask", maskUnits: "userSpaceOnUse", ...area });
        mask.append(svg("rect", { ...area, fill: "url(#load-dots)" }));
        const view = svg("g", { "clip-path": "url(#load-clip)" });
        this.moving = svg("g");
        view.append(this.moving);
        this.drawStages(x);

        this.tips = [];
        const lines = [];
        for (const entity of this.series.filter(s => s.colour <= COLOURS)) {
            entity.runs = this.runs(entity.value);
            for (const run of entity.runs) {
                const path = this.path(run, x);
                this.moving.append(svg("path", { class: `wash s${entity.colour}`, d: `${path}L${x(run.points.at(-1).t)} ${y(0)}L${x(run.points[0].t)} ${y(0)}Z` }));
                lines.push(svg("path", { class: `line s${entity.colour}`, d: path }));
            }
            this.tips.push([entity, svg("circle", { class: `tip s${entity.colour}`, r: 5 })]);
        }
        this.moving.append(...lines);

        this.cross = svg("line", { class: "cross", y1: TOP, y2: y(0), visibility: "hidden" });
        this.chart.setAttribute("viewBox", `0 0 ${this.width} ${HEIGHT}`);
        this.chart.replaceChildren(clip, dots, mask, frame, view, this.cross, ...this.tips.map(([, tip]) => tip));
        this.move();
        this.fillDevices();
        this.fillTable();
    }

    /** Runs of readings without a hole between them. */
    runs(value) {
        const runs = [];
        for (const sample of this.samples) {
            const v = value(sample);
            if (v === null) {
                continue;
            }
            const last = runs.at(-1);
            if (last && sample.at - last.points.at(-1).t <= GAP) {
                last.points.push({ t: sample.at, v });
            } else {
                runs.push({ points: [{ t: sample.at, v }] });
            }
        }
        for (const run of runs) {
            run.slopes = slopes(run.points);
        }
        return runs;
    }

    path({ points, slopes }, x) {
        let d = `M${x(points[0].t)} ${y(points[0].v)}`;
        for (let i = 1; i < points.length; i++) {
            const [a, b] = [points[i - 1], points[i]];
            const third = (b.t - a.t) / 3;
            d += `C${x(a.t + third)} ${y(a.v + slopes[i - 1] * third)} ${x(b.t - third)} ${y(b.v - slopes[i] * third)} ${x(b.t)} ${y(b.v)}`;
        }
        return d;
    }

    /** The height of the drawn line at any moment, so that the dot at its end sits on it. */
    valueAt(runs, t) {
        const run = runs.find(r => r.points[0].t <= t && t <= r.points.at(-1).t);
        if (!run) {
            return null;
        }
        const i = Math.max(run.points.findIndex(p => p.t >= t), 1);
        const [a, b] = [run.points[i - 1], run.points[i]];
        if (!b) {
            return a.v;
        }
        const h = b.t - a.t, s = (t - a.t) / h;
        return (1 + 2 * s) * (1 - s) ** 2 * a.v + s * (1 - s) ** 2 * h * run.slopes[i - 1] + s * s * (3 - 2 * s) * b.v - s * s * (1 - s) * h * run.slopes[i];
    }

    drawStages(x) {
        let stage = null, from = 0, other = false;
        const close = to => {
            if (stage !== null) {
                const width = (to - from) * this.scale;
                this.moving.append(svg("rect", { class: other ? "stage other" : "stage", x: x(from), y: 0, width, height: y(0) }));
                if (width > stage.length * 7 + 12) {
                    this.moving.append(svg("text", { x: x(from) + 7, y: 14 }, stage));
                }
                other = !other;
            }
        };
        for (const sample of this.samples) {
            if (sample.stage !== stage) {
                close(sample.at);
                [stage, from] = [sample.stage, sample.at];
            }
        }
        close(this.samples.at(-1).at);
    }

    tick() {
        if (this.still.matches) {
            return;
        }
        this.frame ??= requestAnimationFrame(() => {
            this.frame = undefined;
            if (this.isConnected) {
                this.move();
                this.tick();
            }
        });
    }

    move() {
        const edge = this.edge = this.now() - LAG;
        const right = this.width - RIGHT;
        this.moving.setAttribute("transform", `translate(${right - (edge - this.origin) * this.scale} 0)`);
        for (const [{ runs }, tip] of this.tips) {
            // A late reading leaves the dot at the end of the line instead of in the air.
            const t = Math.min(edge, runs.at(-1)?.points.at(-1).t ?? 0);
            const value = this.valueAt(runs, t);
            const x = right - (edge - t) * this.scale;
            tip.setAttribute("visibility", value === null || x < LEFT ? "hidden" : "visible");
            tip.setAttribute("cx", x);
            tip.setAttribute("cy", y(value ?? 0));
        }
        if (this.pointer !== null) {
            this.point();
        }
    }

    /** Snaps to the nearest reading and lists every line there. */
    point() {
        const right = this.width - RIGHT;
        const t = this.edge - (right - this.pointer) / this.scale;
        const near = this.samples.reduce((best, s) => Math.abs(s.at - t) < Math.abs(best.at - t) && s.at <= this.edge ? s : best);
        const x = right - (this.edge - near.at) * this.scale;
        if (x < LEFT || x > right) {
            this.readout.hidden = true;
            this.cross.setAttribute("visibility", "hidden");
            return;
        }
        this.cross.setAttribute("x1", x);
        this.cross.setAttribute("x2", x);
        this.cross.setAttribute("visibility", "visible");
        const rows = this.series.map(entity => {
            const row = html("div", `s${Math.min(entity.colour, COLOURS)}`);
            row.append(html("span", "key"), html("strong", "", percent(entity.value(near))), html("span", "", entity.name));
            return row;
        });
        const time = new Date(near.at - this.offset).toLocaleTimeString();
        this.readout.replaceChildren(html("p", "", near.stage ? `${time}, ${near.stage.toLowerCase()}` : time), ...rows);
        this.readout.hidden = false;
        const width = this.readout.offsetWidth;
        this.readout.style.left = `${x + 14 + width > this.width ? x - 14 - width : x + 14}px`;
        this.readout.style.top = `${TOP + 8}px`;
    }

    fillDevices() {
        const latest = this.samples.at(-1);
        this.devices.replaceChildren(...this.series.map(entity => {
            const device = html("div", `s${Math.min(entity.colour, COLOURS)}`);
            const memory = html("dd", "memory");
            if (entity.total) {
                const meter = html("meter");
                [meter.max, meter.value] = [entity.total, entity.used ?? 0];
                memory.append(meter, `${gigabytes(entity.used ?? 0)} of ${gigabytes(entity.total)} ${entity.kind}${entity.celsius ? `, ${entity.celsius}\u00a0°C` : ""}`);
            }
            device.append(html("span", "key"), html("dt", "", entity.name), html("dd", "now", percent(entity.value(latest))), memory);
            return device;
        }));
        if (latest.gpus.length === 0) {
            this.devices.append(html("p", "hint", "No GPU visible."));
        }
    }

    /** One row for every ten seconds, newest first. */
    fillTable() {
        if (!this.table.open) {
            return;
        }
        const table = html("table");
        table.createTHead().insertRow().append(...["Time", "Job", ...this.series.map(s => s.name)].map(name => html("th", "", name)));
        const body = table.createTBody();
        let last = Infinity;
        for (const sample of this.samples.toReversed()) {
            if (last - sample.at < 9_500) {
                continue;
            }
            last = sample.at;
            const cells = [new Date(sample.at - this.offset).toLocaleTimeString(), sample.stage ?? "", ...this.series.map(s => percent(s.value(sample)))];
            body.insertRow().append(...cells.map(text => html("td", "", text)));
        }
        this.table.querySelector("div").replaceChildren(table);
    }
}

customElements.define("load-chart", LoadChart);
