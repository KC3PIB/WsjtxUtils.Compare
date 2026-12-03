(() => {
    "use strict";
    const root = document.getElementById("analysis");
    // ReportDashboard embeds the data so saved reports work offline without any fetches.
    const data = JSON.parse(document.getElementById("chart-payload").textContent);
    const picker = document.getElementById("chart-band");
    const tables = [...root.querySelectorAll("[data-chart-data]")];
    const css = getComputedStyle(root);
    const color = (name) => css.getPropertyValue("--" + name).trim();
    const readPalette = () => ({
        a: color("a"),
        b: color("b"),
        both: color("both"),
        zero: color("zero"),
        ink: color("ink"),
        muted: color("muted"),
        line: color("line"),
        gap: color("gap"),
        gapMark: color("gap-mark"),
        partial: color("partial"),
        plot: color("plot"),
        laneMatch: color("lane-match"),
        laneOther: color("lane-other"),
        laneTx: color("lane-tx"),
        laneUnavailable: color("lane-unavailable"),
    });
    let palette = readPalette();
    const nameA = document.getElementById("setup-name-a").textContent;
    const nameB = document.getElementById("setup-name-b").textContent;
    const setupA = nameA === nameB ? nameA + " (A)" : nameA;
    const setupB = nameA === nameB ? nameB + " (B)" : nameB;
    const compass = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
    const distance = ["<500", "500–1,499", "1,500–2,999", "3,000–5,999", "6,000+"];
    const sum = (list, key) => list.reduce((total, item) => total + item[key], 0);
    const fmt = new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 });
    const n = (value) => fmt.format(value);
    const signed = (value) => (value > 0 ? "+" + n(value) : value < 0 ? "−" + n(-value) : "0");
    const db = (value) => (value === null ? "—" : signed(value) + " dB");
    const deltaLabel = (bin) =>
        bin.from === null
            ? "≤ " + signed(bin.to)
            : bin.to === null
              ? "≥ " + signed(bin.from)
              : signed(bin.from);
    const intervalStamp = (offset) =>
        new Date(data.start + offset).toISOString().slice(0, 23).replace("T", " ");
    const ticksPerSecond = 10_000_000;
    const binTicks = data.binMilliseconds * 10_000;
    // Round once, after summing the selected bins. Match ReportHtml.Duration.
    const duration = (ticks) => {
        if (ticks === 0) return "0 s";
        if (ticks < ticksPerSecond) return "<1 s";
        const seconds =
            Math.floor(ticks / ticksPerSecond) + (ticks % ticksPerSecond >= ticksPerSecond / 2 ? 1 : 0);
        if (seconds < 60) return seconds + " s";
        if (seconds < 3600) return Math.floor(seconds / 60) + "m " + (seconds % 60) + "s";
        return (
            Math.floor(seconds / 3600) + "h " + (Math.floor(seconds / 60) % 60) + "m " + (seconds % 60) + "s"
        );
    };
    const comparablePercent = (ticks) => {
        if (ticks === 0 || ticks === binTicks) return ticks === 0 ? "0%" : "100%";
        const share = (ticks / binTicks) * 100;
        return share < 0.05 ? "<0.1%" : share >= 99.95 ? "<100%" : n(share) + "%";
    };
    const stamp = (index) => new Date(data.start + index * data.binMilliseconds).toISOString();
    const boundaryStamp = (index) => stamp(index).slice(0, 19).replace("T", " ");
    const span = data.binMilliseconds / 60_000;
    const binText = span < 1 ? n(span * 60) + " s" : span < 60 ? n(span) + " min" : n(span / 60) + " h";
    const note = (id, value) => (root.querySelector("#" + id + "-note").textContent = value);
    const counts = (row) =>
        `Both ${n(row.both)}${row.flaggedPairs ? ` (${n(row.flaggedPairs)} flagged)` : ""} · A only ${n(row.onlyA)} · B only ${n(row.onlyB)}`;
    const stationGridHint =
        "Set StationGrid or have both WSJT-X receivers report the same valid station grid.";
    const comparisonSide = (value) => (value > 0 ? "b" : value < 0 ? "a" : "zero");
    const advantage = (value) => palette[comparisonSide(value)];
    const signalRange = (value, width) => (width === 1 ? n(value) : n(value) + " to " + n(value + width - 1));
    const cell = (tag, text) => Object.assign(document.createElement(tag), { textContent: text });
    const button = (text) => Object.assign(cell("button", text), { type: "button" });
    const rowElement = (label, values) => {
        const row = document.createElement("tr");
        const header = Object.assign(document.createElement("th"), { scope: "row" });
        header.append(label);
        row.append(header, ...values.map((value) => cell("td", value)));
        return row;
    };
    let current, selectedSlot, view, selectedRange;
    let suppressTimelineClick = false;

    class Plot {
        constructor(id) {
            this.canvas = document.getElementById(id);
            this.reading = document.getElementById(id + "-reading");
            this.hits = [];
            this.canvas.addEventListener("click", (event) => {
                if (id === "timeline" && suppressTimelineClick) {
                    suppressTimelineClick = false;
                    return;
                }
                const bounds = this.canvas.getBoundingClientRect();
                const x = event.clientX - bounds.left,
                    y = event.clientY - bounds.top;
                // Check marks in reverse draw order so the visible mark wins when targets overlap.
                for (let index = this.hits.length - 1; index >= 0; index--) {
                    const mark = this.hits[index];
                    if (x < mark.x || x > mark.x + mark.w || y < mark.y || y > mark.y + mark.h) continue;
                    this.reading.textContent = mark.label;
                    mark.onSelect?.();
                    if (mark.stationPath) {
                        stationPath.value = mark.stationPath;
                        filterStations();
                    }
                    return;
                }
                if (id !== "passband") this.reading.textContent = "";
            });
        }
        reset() {
            const { width, height } = this.canvas.getBoundingClientRect();
            this.w = width;
            this.h = height;
            const scale = Math.min(devicePixelRatio || 1, 2);
            this.canvas.width = Math.round(width * scale);
            this.canvas.height = Math.round(height * scale);
            this.ctx = this.canvas.getContext("2d");
            this.ctx.scale(scale, scale);
            this.ctx.font = "11px " + css.fontFamily;
            this.ctx.textBaseline = "middle";
            this.hits = [];
        }
        text(value, x, y, align = "center") {
            this.ctx.fillStyle = palette.muted;
            this.ctx.textAlign = align;
            this.ctx.fillText(value, x, y);
        }
        line(x1, y1, x2, y2, ink = palette.line, dashed = false) {
            const c = this.ctx;
            c.strokeStyle = ink;
            c.setLineDash(dashed ? [4, 4] : []);
            c.beginPath();
            c.moveTo(x1, y1);
            c.lineTo(x2, y2);
            c.stroke();
            c.setLineDash([]);
        }
        rect(x, y, w, h, ink) {
            this.ctx.fillStyle = ink;
            this.ctx.fillRect(x, y, w, h);
        }
        marker(x, y, radius, category, label, stationPath) {
            const c = this.ctx;
            c.fillStyle = palette[category];
            c.beginPath();
            if (category === "zero") {
                c.arc(x, y, radius, 0, Math.PI * 2);
            } else {
                const direction = category === "b" ? -1 : 1;
                c.moveTo(x, y + direction * radius);
                c.lineTo(x - radius, y - direction * radius * 0.65);
                c.lineTo(x + radius, y - direction * radius * 0.65);
                c.closePath();
            }
            c.strokeStyle = palette.plot;
            c.lineWidth = 2;
            c.stroke();
            c.lineWidth = 1;
            c.fill();
            if (label) {
                const target = Math.max(radius, 9);
                this.hit(x - target, y - target, target * 2, target * 2, label, stationPath);
            }
        }
        hit(x, y, w, h, label, stationPath, onSelect) {
            this.hits.push({ x, y, w, h, label, stationPath, onSelect });
        }
        empty(message) {
            this.text(message, this.w / 2, this.h / 2);
        }
    }

    const plots = Object.fromEntries(
        ["delta", "timeline", "scatter", "bearing", "paths", "distance", "passband", "cycles", "offsets"].map(
            (id) => [id, new Plot(id)],
        ),
    );
    const supportsPlots = Boolean(plots.timeline.canvas.getContext("2d"));

    const receiverOnBand = (state, series) => state.band === series.band && state.mode === series.mode;
    const comparison = (interval, series) =>
        !interval.comparable
            ? interval.reason
            : receiverOnBand(interval.a, series)
              ? interval.reason
              : `Matching tuning on ${interval.a.band} ${interval.a.mode}`;

    function timeWindow(series) {
        if (data.series.length === 1) return { first: 0, values: series.time };
        const active = (bin) => bin.comparableTicks > 0 || bin.both + bin.onlyA + bin.onlyB > 0;
        let first = series.time.findIndex(active);
        if (first < 0) return { first: 0, values: series.time };
        let end = series.time.length;
        while (end > first + 1 && !active(series.time[end - 1])) end--;
        // Include retuning periods during which either receiver stayed on the selected band and mode.
        for (const interval of data.receiverIntervals) {
            if (!receiverOnBand(interval.a, series) && !receiverOnBand(interval.b, series)) continue;
            first = Math.min(first, Math.floor(interval.from / data.binMilliseconds));
            end = Math.max(end, Math.ceil(interval.until / data.binMilliseconds));
        }
        return { first, values: series.time.slice(first, end) };
    }

    function pattern(plot, fill, style) {
        const tile = document.createElement("canvas");
        tile.width = tile.height = 8;
        const c = tile.getContext("2d");
        c.fillStyle = fill;
        c.fillRect(0, 0, 8, 8);
        c.fillStyle = c.strokeStyle = palette.plot;
        c.lineWidth = 1.5;
        c.beginPath();
        if (style === "diagonal") {
            c.moveTo(-4, 4);
            c.lineTo(4, -4);
            c.moveTo(0, 8);
            c.lineTo(8, 0);
            c.moveTo(4, 12);
            c.lineTo(12, 4);
            c.stroke();
        } else if (style === "dots") {
            c.arc(4, 4, 1.35, 0, Math.PI * 2);
            c.fill();
        } else if (style === "vertical") {
            c.fillRect(3, 0, 2, 8);
        } else {
            c.fillRect(0, 3, 8, 2);
        }
        return plot.ctx.createPattern(tile, "repeat") ?? fill;
    }

    function deltaHistogram(p, series) {
        const bins = series.deltas;
        if (!bins.length) {
            p.empty("No paired SNR samples");
            return;
        }

        const left = 43,
            right = p.w - 15,
            top = 22,
            bottom = p.h - 38;
        const step = (right - left) / bins.length;
        const tick = Math.max(1, Math.ceil(Math.max(...bins.map((bin) => bin.count)) / 3));
        const scale = (bottom - top) / (tick * 3);
        for (let i = 0; i <= 3; i++) {
            const y = bottom - i * tick * scale;
            p.line(left, y, right, y);
            p.text(n(i * tick), left - 5, y, "right");
        }
        p.text("Pairs", left, 11, "left");
        const center = (left + right) / 2;
        p.line(center, top + 8, center, bottom, palette.zero, true);
        const stride = p.w < 390 ? Math.ceil(bins.length / 5) : Math.ceil(bins.length / 11);
        bins.forEach((bin, index) => {
            const x = left + step * index,
                label = deltaLabel(bin);
            const height = bin.count * scale;
            const direction = bin.to < 0 ? "a" : bin.from > 0 ? "b" : "zero";
            if (bin.count) p.rect(x + step * 0.14, bottom - height, step * 0.72, height, palette[direction]);
            const centerBin = index === Math.floor(bins.length / 2);
            if (
                centerBin ||
                index === 0 ||
                index === bins.length - 1 ||
                (index > 1 && index < bins.length - 2 && (index - Math.floor(bins.length / 2)) % stride === 0)
            )
                p.text(
                    label,
                    x + step / 2,
                    bottom + 12,
                    index === 0 ? "left" : index === bins.length - 1 ? "right" : "center",
                );
            p.hit(x, top + 8, step, bottom - top + 14, `${label} dB (B − A) · ${n(bin.count)} pairs`);
        });
        p.text("B − A (dB)", center, p.h - 9);
    }

    function clippedIntervals(first, length) {
        const from = first * data.binMilliseconds,
            until = from + length * data.binMilliseconds;
        return data.receiverIntervals.filter((interval) => interval.from < until && interval.until > from);
    }

    function receiverLanes(p, series, first, length, left, right) {
        const from = first * data.binMilliseconds;
        const until = from + length * data.binMilliseconds;
        const x = (offset) => left + ((offset - from) * (right - left)) / (until - from);
        const yA = p.h - 78,
            yB = p.h - 59,
            h = 13;
        const other = pattern(p, palette.laneOther, "diagonal");
        const tx = pattern(p, palette.laneTx, "vertical");
        const unavailable = pattern(p, palette.laneUnavailable, "horizontal");
        const ink = (state, interval) =>
            state.status === "transmitting"
                ? tx
                : state.status !== "tuned"
                  ? unavailable
                  : interval.comparable && receiverOnBand(state, series)
                    ? palette.laneMatch
                    : other;

        p.text("A", left - 7, yA + h / 2, "right");
        p.text("B", left - 7, yB + h / 2, "right");
        for (const interval of clippedIntervals(first, length)) {
            const begin = x(Math.max(from, interval.from));
            const end = x(Math.min(until, interval.until));
            p.rect(begin, yA, end - begin, h, ink(interval.a, interval));
            p.rect(begin, yB, end - begin, h, ink(interval.b, interval));
            p.hit(
                begin,
                yA,
                end - begin,
                yB + h - yA,
                `${intervalStamp(interval.from)} to ${intervalStamp(interval.until)} UTC · ${comparison(interval, series)} · A ${interval.a.label} · B ${interval.b.label}`,
            );
        }
    }

    function timeline(p, series) {
        const { first, values } = timeWindow(series);
        const left = 46,
            right = p.w - 15,
            top = 23,
            bottom = p.h - 148;
        const dx = (right - left) / values.length;
        const peak = Math.max(1, ...values.map((v) => v.both + v.onlyA + v.onlyB));
        const countStep = Math.max(1, Math.ceil(peak / 4));
        const countMax = countStep * 4;
        const mid = p.h - 114;
        const limit = Math.max(1, ...values.map((v) => Math.abs(v.median ?? 0)));
        const deltaY = (value) => mid - (value / limit) * 18;
        const aPattern = pattern(p, palette.a, "diagonal"),
            bPattern = pattern(p, palette.b, "dots");
        values.forEach((v, i) => {
            const x = left + i * dx,
                y = p.h - 30;
            if (!v.comparableTicks) {
                p.rect(x, top, dx, p.h - 94 - top, palette.gap);
                p.rect(x, y, dx, 7, palette.gapMark);
            } else if (v.comparableTicks < binTicks) {
                const c = p.ctx;
                c.save();
                c.beginPath();
                c.rect(x, y, dx, 7);
                c.clip();
                for (let offset = -8; offset < dx; offset += 6)
                    p.line(x + offset, y + 8, x + offset + 8, y, palette.partial);
                c.restore();
            }
        });
        for (let i = 0; i <= 4; i++) {
            const y = bottom - ((bottom - top) * i) / 4;
            p.line(left, y, right, y);
            p.text(n(i * countStep), left - 6, y, "right");
        }
        p.text("Decodes", left, 10, "left");
        p.text("B−A", left - 6, mid, "right");
        p.text("+" + n(limit), left - 6, deltaY(limit), "right");
        p.text("−" + n(limit), left - 6, deltaY(-limit), "right");
        p.line(left, mid, right, mid, palette.zero, true);
        let previous;
        values.forEach((v, i) => {
            const x = left + i * dx;
            let y = bottom;
            for (const [value, ink] of [
                [v.both, palette.both],
                [v.onlyA, aPattern],
                [v.onlyB, bPattern],
            ]) {
                const height = (value / countMax) * (bottom - top);
                p.rect(x + dx * 0.12, y - height, dx * 0.76, height, ink);
                y -= height;
            }
            if (v.median !== null) {
                const point = [x + dx / 2, deltaY(v.median)];
                if (previous) p.line(...previous, ...point, palette.both);
                p.marker(...point, 4, comparisonSide(v.median));
                previous = point;
            } else {
                previous = null;
            }
            p.hit(
                x,
                top,
                dx,
                p.h - top - 94,
                `${stamp(first + i)
                    .slice(0, 19)
                    .replace(
                        "T",
                        " ",
                    )} UTC · ${counts(v)} · Median B − A ${db(v.median)} · ${duration(v.comparableTicks)} comparable (${comparablePercent(v.comparableTicks)} of bin)`,
            );
        });
        receiverLanes(p, series, first, values.length, left, right);
        if (selectedSlot !== undefined) {
            const x = left + ((selectedSlot - data.start) / data.binMilliseconds - first) * dx;
            p.line(x, top, x, p.h - 36, palette.ink, true);
        }
        const markCount = Math.min(values.length, p.w < 470 ? 3 : 6);
        const crossesDay = stamp(first).slice(0, 10) !== stamp(first + values.length - 1).slice(0, 10);
        for (let i = 0; i < markCount; i++) {
            const index = markCount === 1 ? 0 : Math.round((i * (values.length - 1)) / (markCount - 1));
            const mark = stamp(first + index);
            const label = crossesDay
                ? mark.slice(5, span < 1 ? 19 : 16).replace("T", " ")
                : mark.slice(11, span < 1 ? 19 : 16);
            p.text(
                label,
                left + index * dx + dx / 2,
                p.h - 12,
                i === 0 && markCount > 1 ? "left" : i === markCount - 1 && markCount > 1 ? "right" : "center",
            );
        }
        note(
            "timeline",
            `Full timeline · ${binText} UTC bins · ${duration(sum(values, "comparableTicks"))} comparable. Receiver lanes use exact status times. A decode qualifies only if its full slot is comparable.`,
        );
    }

    function scatter(p, series) {
        const cells = series.signals;
        if (!cells.length) {
            p.empty("No paired SNR samples");
            note("scatter", "Shows shared decodes that qualify for paired SNR statistics.");
            return;
        }
        const min = Math.min(...cells.map((s) => Math.min(s.a, s.b)));
        const max = Math.max(...cells.map((s) => Math.max(s.a, s.b)));
        const step = Math.max(1, Math.ceil((max - min + 2) / 5));
        const low = Math.floor((min - 1) / step) * step;
        const high = Math.ceil((max + 1) / step) * step;
        const top = 20,
            side = Math.min(p.w - 60, p.h - 63);
        const left = Math.max(37, (p.w - side) / 2);
        const x = (value) => left + ((value - low) * side) / (high - low);
        const y = (value) => top + ((high - value) * side) / (high - low);
        for (let tick = low; tick <= high; tick += step) {
            p.line(x(tick), top, x(tick), top + side);
            p.line(left, y(tick), left + side, y(tick));
            p.text(n(tick), x(tick), top + side + 11);
            p.text(n(tick), left - 5, y(tick), "right");
        }
        p.line(x(low), y(low), x(high), y(high), palette.zero, true);
        p.text("B SNR (dB)", left, 9, "left");
        p.text("A SNR (dB)", left + side / 2, top + side + 29);
        const peak = Math.max(...cells.map((s) => s.count));
        for (const cell of cells)
            p.marker(
                x(cell.a),
                y(cell.b),
                2 + 4 * Math.sqrt(cell.count / peak),
                comparisonSide(cell.b - cell.a),
                `A ${signalRange(cell.a, series.signalBinDb)} dB · B ${signalRange(cell.b, series.signalBinDb)} dB · ${n(cell.count)} pairs in cell`,
            );
        note(
            "scatter",
            `${n(sum(cells, "count"))} paired transmissions · ${n(series.signalBinDb)} dB cells · Larger markers contain more pairs. The dotted line shows equal SNR.`,
        );
    }

    function polarGrid(p, labels, samples) {
        const x = p.w / 2,
            y = p.h / 2;
        const r = Math.max(8, Math.min(x, y) - (samples ? 47 : 28));
        const compact = new Intl.NumberFormat(undefined, { notation: "compact", maximumFractionDigits: 1 });
        for (let i = 1; i <= 4; i++) {
            p.ctx.beginPath();
            p.ctx.strokeStyle = palette.line;
            p.ctx.arc(x, y, (r * i) / 4, 0, Math.PI * 2);
            p.ctx.stroke();
        }
        for (let i = 0; i < 8; i++) {
            const a = (i * Math.PI) / 4;
            p.line(x, y, x + r * Math.sin(a), y - r * Math.cos(a));
            const labelX = x + (r + 14) * Math.sin(a);
            const labelY = y - (r + 14) * Math.cos(a);
            // Stack the east and west counts so longer values leave room for the compass labels.
            const stack = samples && (i === 2 || i === 6);
            p.text(compass[i], labelX, stack ? labelY - 7 : labelY);
            if (samples)
                p.text(
                    compact.format(samples[i]),
                    stack ? labelX : x + (r + 31) * Math.sin(a),
                    stack ? labelY + 8 : y - (r + 31) * Math.cos(a),
                );
        }
        labels.forEach((label, i) => p.text(label, x + 4, y - (r * (i + 1)) / 4 - 8, "left"));
        return { x, y, r };
    }

    function bearing(p, series) {
        if (!series.bearings.some((v) => v.measurement.count)) {
            p.empty("No bearing SNR samples");
            note(
                "bearing",
                data.hasStationGrid
                    ? "Requires shared decodes eligible for SNR statistics with usable transmitting grids and bearings."
                    : stationGridHint,
            );
            return;
        }
        const limit = Math.max(
            4,
            Math.ceil(Math.max(...series.bearings.map((v) => Math.abs(v.measurement.median))) / 4) * 4,
        );
        const { x, y, r } = polarGrid(
            p,
            [1, 2, 3, 4].map((i) => n((limit * i) / 4)),
            series.bearings.map((v) => v.measurement.count),
        );
        series.bearings.forEach((b, i) => {
            const m = b.measurement;
            if (!m.count) return;
            const angle = (i / 4 - 0.5) * Math.PI;
            const size = (Math.abs(m.median) / limit) * r;
            const c = p.ctx;
            if (size > 0) {
                c.fillStyle = advantage(m.median);
                c.beginPath();
                c.moveTo(x, y);
                c.arc(x, y, size, angle - 0.29, angle + 0.29);
                c.closePath();
                c.fill();
            }
            const end = Math.max(8, size);
            p.marker(
                x + Math.cos(angle) * end,
                y + Math.sin(angle) * end,
                6,
                comparisonSide(m.median),
                `${compass[i]} · Median B − A ${db(m.median)} · ${n(m.count)} pairs · Middle 80% ${db(m.lower)} to ${db(m.upper)}`,
                `bearing:${i}`,
            );
        });
        note(
            "bearing",
            "Radius shows the median SNR difference. Select a mark to find stations in its sector.",
        );
    }

    function paths(p, series) {
        if (!series.paths.length) {
            p.empty("No gridded paths");
            note(
                "paths",
                data.hasStationGrid
                    ? "Requires decodes with transmitting grids and a known path."
                    : stationGridHint,
            );
            return;
        }
        const span = Math.max(1000, Math.ceil(Math.max(...series.paths.map((v) => v.km)) / 1000) * 1000);
        const { x, y, r } = polarGrid(
            p,
            [1, 2, 3, 4].map((i) => n((span * i) / 4)),
        );
        const peak = Math.max(...series.paths.map((v) => v.both + v.onlyA + v.onlyB));
        for (const cell of [...series.paths].sort(
            (a, b) => b.both + b.onlyA + b.onlyB - (a.both + a.onlyA + a.onlyB),
        )) {
            const angle = (cell.bearing * Math.PI) / 180;
            const radius = (cell.km * r) / span;
            const total = cell.both + cell.onlyA + cell.onlyB;
            p.marker(
                x + Math.sin(angle) * radius,
                y - Math.cos(angle) * radius,
                3 + 6 * Math.sqrt(total / peak),
                comparisonSide(cell.onlyB - cell.onlyA),
                `${cell.km === 0 ? "Station grid" : `~${n(cell.km)} km · ${n(cell.bearing)}°`} · ${counts(cell)}`,
            );
        }
        note(
            "paths",
            `${n(series.located)} of ${n(series.total)} transmissions have usable paths. Markers group nearby paths by 500 km and 10°.`,
        );
    }

    function distanceProfile(p, series) {
        if (!series.distances.some((v) => v.measurement.count)) {
            p.empty("No distance SNR samples");
            note(
                "distance",
                data.hasStationGrid
                    ? "Requires shared decodes eligible for SNR statistics with usable transmitting grids."
                    : stationGridHint,
            );
            return;
        }
        const left = 42,
            right = p.w - 15,
            top = 19,
            bottom = p.h - 50;
        const step = (right - left) / distance.length;
        const values = series.distances;
        const compact = p.w < 400;
        const labels = compact ? ["<0.5", "0.5–1.5", "1.5–3", "3–6", "6+"] : distance;
        const limit = Math.max(
            2,
            Math.ceil(
                Math.max(
                    ...values.map((v) =>
                        Math.max(Math.abs(v.measurement.lower), Math.abs(v.measurement.upper)),
                    ),
                ) / 2,
            ) * 2,
        );
        const y = (value) => bottom - ((value + limit) / (limit * 2)) * (bottom - top);
        for (const tick of [-limit, -limit / 2, 0, limit / 2, limit]) {
            p.line(left, y(tick), right, y(tick), tick === 0 ? palette.zero : palette.line, tick === 0);
            p.text(n(tick), left - 5, y(tick), "right");
        }
        values.forEach((v, i) => {
            const x = left + step * (i + 0.5);
            const m = v.measurement;
            p.text(labels[i], x, bottom + 14);
            p.text(n(m.count), x, bottom + 29);
            if (!m.count) return;
            const ink = advantage(m.median);
            p.line(x, y(m.lower), x, y(m.upper), ink);
            p.line(x - 5, y(m.lower), x + 5, y(m.lower), ink);
            p.line(x - 5, y(m.upper), x + 5, y(m.upper), ink);
            p.marker(x, y(m.median), 6, comparisonSide(m.median));
            p.hit(
                x - step / 2,
                top,
                step,
                bottom - top,
                `${distance[i]} km · Median B − A ${db(m.median)} · ${n(m.count)} pairs · Middle 80% ${db(m.lower)} to ${db(m.upper)}`,
                `distance:${i}`,
            );
        });
        p.text("B − A (dB)", left, 8, "left");
        p.text(compact ? "Distance (1,000 km)" : "Distance (km)", (left + right) / 2, p.h - 7);
        note(
            "distance",
            "The lower numbers count paired samples. Markers show medians and whiskers show the middle 80%.",
        );
    }

    const passbandPicker = document.getElementById("passband-bin");
    const passbandInspector = document.getElementById("passband-inspector");
    const passbandSamples = document.getElementById("passband-samples");
    const offsetNumber = new Intl.NumberFormat(undefined, { maximumFractionDigits: 3 });
    const offsetValue = (value) =>
        value === 0 ? "0" : (value < 0 ? "−" : "+") + offsetNumber.format(Math.abs(value));
    const diagnosticTotal = (v) => v.both + v.onlyA + v.onlyB;
    const audioLabel = (v) =>
        v.from === null
            ? "< 0 Hz"
            : v.until === null
              ? "≥ " + n(v.from) + " Hz"
              : n(v.from) + " to <" + n(v.until) + " Hz";
    const compactAudio = (v) => (v.from === null ? "<0" : (v.until === null ? "≥" : "") + n(v.from / 1000));
    const utcLabel = (value) =>
        new Date(value)
            .toISOString()
            .slice(0, 23)
            .replace("T", " ")
            .replace(/\.000$/, "");
    const emptyCycles = (v) => v.comparableCycles - v.activeCycles;

    function diagnosticWindow(series) {
        const d = series.diagnostics;
        const { first, values } = timeWindow(series);
        const from = data.start + first * data.binMilliseconds;
        const until = from + values.length * data.binMilliseconds;
        const start = Math.max(0, Math.floor((from - d.start) / d.binMilliseconds));
        const end = Math.ceil((until - d.start) / d.binMilliseconds);
        return {
            start: d.start + start * d.binMilliseconds,
            width: d.binMilliseconds,
            values: d.time.slice(start, end),
        };
    }

    function countBars(p, values, bottom, visit) {
        const left = 44,
            right = p.w - 14,
            top = 24;
        const step = Math.max(1, Math.ceil(Math.max(...values.map(diagnosticTotal)) / 4));
        const dx = (right - left) / values.length;
        const patterns = [palette.both, pattern(p, palette.a, "diagonal"), pattern(p, palette.b, "dots")];
        p.text("Decodes", left, 11, "left");
        for (let i = 0; i <= 4; i++) {
            const y = bottom - ((bottom - top) * i) / 4;
            p.line(left, y, right, y);
            p.text(n(i * step), left - 5, y, "right");
        }
        values.forEach((v, i) => {
            const x = left + i * dx;
            let y = bottom;
            [v.both, v.onlyA, v.onlyB].forEach((value, j) => {
                const height = (value / (step * 4)) * (bottom - top);
                if (height) p.rect(x + dx * 0.12, y - height, dx * 0.76, height, patterns[j]);
                y -= height;
            });
            visit(v, i, x, dx, top);
        });
        return { left, right };
    }

    function axisLabels(p, left, right, length, y, format, maxLabels = 5) {
        const max = Math.min(maxLabels, length);
        for (let i = 0; i < max; i++) {
            const index = max === 1 ? 0 : Math.round((i * (length - 1)) / (max - 1));
            const label = format(index);
            const half = p.ctx.measureText(label).width / 2;
            const x = left + ((index + 0.5) / length) * (right - left);
            p.text(label, Math.max(left + half, Math.min(x, right - half)), y);
        }
    }

    function passband(p, series) {
        const bins = series.diagnostics.passband;
        if (!bins.length) {
            p.empty("No comparable decodes");
            return;
        }
        const { left, right } = countBars(p, bins, p.h - 41, (v, i, x, dx, top) => {
            if (i === Number(passbandPicker.value)) p.line(x, top, x + dx, top, palette.ink);
            p.hit(x, top, dx, p.h - top - 34, `${audioLabel(v)} · ${counts(v)}`, undefined, () => {
                passbandPicker.value = i;
                inspectPassband();
            });
        });
        axisLabels(p, left, right, bins.length, p.h - 27, (i) => compactAudio(bins[i]));
        p.text("Audio offset (kHz) · lower bin edge", (left + right) / 2, p.h - 11);
    }

    function inspectPassband(redraw = true) {
        const bin = current.diagnostics.passband[Number(passbandPicker.value)];
        document.getElementById("passband-reading").textContent = bin
            ? `${audioLabel(bin)} · ${counts(bin)}`
            : "";
        passbandSamples.hidden = !bin?.examples.length;
        if (bin) {
            passbandSamples
                .querySelector("tbody")
                .replaceChildren(
                    ...bin.examples.map((decode) =>
                        rowElement(utcLabel(decode.slot), [
                            decode.snrA === null
                                ? "B only"
                                : decode.snrB === null
                                  ? "A only"
                                  : decode.lowA || decode.lowB
                                    ? "Both (flagged)"
                                    : "Both",
                            decode.message,
                        ]),
                    ),
                );
        }
        if (redraw && supportsPlots) drawPlot(plots.passband, passband, current);
    }

    function utcAxis(p, left, right, window) {
        const { start, width, values } = window;
        const crossesDay =
            new Date(start).toISOString().slice(0, 10) !==
            new Date(start + (values.length - 1) * width).toISOString().slice(0, 10);
        axisLabels(
            p,
            left,
            right,
            values.length,
            p.h - 12,
            (i) => {
                const mark = new Date(start + i * width).toISOString();
                const until = width >= 60_000 || crossesDay ? 16 : width % 1000 ? 21 : 19;
                return crossesDay ? mark.slice(5, until).replace("T", " ") : mark.slice(11, until) + " UTC";
            },
            p.w < 560 ? 3 : 5,
        );
    }

    function cycleStatus(v) {
        return v.comparableCycles
            ? `${n(v.activeCycles)} with decodes · ${n(emptyCycles(v))} with zero decodes`
            : "No comparable cycle";
    }

    function cycles(p, series) {
        const window = diagnosticWindow(series);
        const { start, width, values } = window;
        if (!values.length) return;
        const partial = pattern(p, palette.partial, "diagonal");
        const { left, right } = countBars(p, values, p.h - 40, (v, i, x, dx, top) => {
            if (!v.comparableCycles) p.rect(x, p.h - 31, dx, 7, palette.gapMark);
            else if (emptyCycles(v))
                p.rect(x, p.h - 31, (dx * emptyCycles(v)) / v.comparableCycles, 7, partial);
            p.hit(
                x,
                top,
                dx,
                p.h - top - 23,
                `${utcLabel(start + i * width)} UTC · ${cycleStatus(v)} · ${counts(v)}`,
            );
        });
        utcAxis(p, left, right, window);
    }

    function offsetText(value, unit) {
        return value.count
            ? `${offsetValue(value.mean)} ${unit} mean (${offsetValue(value.min)} to ${offsetValue(value.max)} ${unit}; ${n(value.count)} pairs)`
            : "No samples";
    }

    function offsets(p, series) {
        const window = diagnosticWindow(series);
        const { start, width, values } = window;
        if (!values.some((v) => v.frequency.count || v.timing.count)) {
            p.empty("No shared decodes for this band and mode");
            return;
        }
        const left = 52,
            right = p.w - 14,
            dx = (right - left) / values.length;
        const lane = (p.h - 20) / 2;
        for (const [index, key, unit, label, minimum] of [
            [0, "timing", "s", "Timing", 0.1],
            [1, "frequency", "Hz", "Frequency", 1],
        ]) {
            const top = index * lane + 30,
                bottom = (index + 1) * lane - 12;
            const limit = Math.max(
                minimum,
                ...values.map((v) => Math.max(Math.abs(v[key].min), Math.abs(v[key].max))),
            );
            const y = (value) => (top + bottom) / 2 - ((value / limit) * (bottom - top)) / 2;
            p.text(`${label} B − A (${unit})`, left, top - 16, "left");
            for (const tick of [limit, 0, -limit]) {
                p.line(left, y(tick), right, y(tick), tick === 0 ? palette.zero : palette.line, tick === 0);
                p.text(offsetValue(tick), left - 5, y(tick), "right");
            }
            values.forEach((v, i) => {
                const value = v[key];
                if (!value.count) return;
                const x = left + (i + 0.5) * dx;
                p.line(x, y(value.min), x, y(value.max), palette.ink);
                p.marker(x, y(value.mean), 3, comparisonSide(value.mean));
            });
        }
        values.forEach((v, i) => {
            if (v.frequency.count || v.timing.count)
                p.hit(
                    left + i * dx,
                    18,
                    dx,
                    p.h - 40,
                    `${utcLabel(start + i * width)} UTC · Timing: ${offsetText(v.timing, "s")} · Frequency: ${offsetText(v.frequency, "Hz")}`,
                );
        });
        utcAxis(p, left, right, window);
    }

    // Build exact-value tables on demand to keep the DOM small for large captures.
    function updateTable(details) {
        if (!details.open || !current) return;
        let headings, rows;
        switch (details.dataset.chartData) {
            case "delta": {
                headings = ["B − A (dB)", "Pairs"];
                rows = view.deltas.map((bin) => [deltaLabel(bin), n(bin.count)]);
                break;
            }
            case "passband":
                headings = ["Audio offset", "Both", "A only", "B only"];
                rows = current.diagnostics.passband.map((v) => [
                    audioLabel(v),
                    n(v.both),
                    n(v.onlyA),
                    n(v.onlyB),
                ]);
                break;
            case "cycles":
            case "offsets": {
                const { start, width, values } = diagnosticWindow(current);
                if (details.dataset.chartData === "cycles") {
                    headings = [
                        "Bin start (UTC)",
                        "Comparable cycles",
                        "Cycles with decodes",
                        "Cycles with zero decodes",
                        "Both",
                        "A only",
                        "B only",
                    ];
                    rows = values.map((v, i) => [
                        utcLabel(start + i * width),
                        n(v.comparableCycles),
                        n(v.activeCycles),
                        v.comparableCycles ? n(emptyCycles(v)) : "—",
                        n(v.both),
                        n(v.onlyA),
                        n(v.onlyB),
                    ]);
                } else {
                    headings = ["Bin start (UTC)", "Timing B − A (s)", "Frequency B − A (Hz)"];
                    rows = values.flatMap((v, i) =>
                        v.frequency.count || v.timing.count
                            ? [
                                  [
                                      utcLabel(start + i * width),
                                      offsetText(v.timing, "s"),
                                      offsetText(v.frequency, "Hz"),
                                  ],
                              ]
                            : [],
                    );
                }
                break;
            }
            case "receiver-time": {
                const { first, values } = timeWindow(current);
                headings = ["From (UTC)", "Until (UTC)", "Receiver A", "Receiver B", "Comparison"];
                rows = clippedIntervals(first, values.length).map((interval) => [
                    intervalStamp(interval.from),
                    intervalStamp(interval.until),
                    interval.a.label,
                    interval.b.label,
                    comparison(interval, current),
                ]);
                break;
            }
            case "signals":
                headings =
                    current.signalBinDb === 1
                        ? ["A SNR (dB)", "B SNR (dB)", "Pairs"]
                        : ["A SNR range (dB)", "B SNR range (dB)", "Pairs"];
                rows = current.signals.map((v) => [
                    signalRange(v.a, current.signalBinDb),
                    signalRange(v.b, current.signalBinDb),
                    n(v.count),
                ]);
                break;
            case "bearing":
            case "distance": {
                const isBearing = details.dataset.chartData === "bearing";
                headings = [
                    isBearing ? "Bearing" : "Distance (km)",
                    "Both",
                    "Flagged shared",
                    "A only",
                    "B only",
                    "SNR pairs",
                    "Median B − A",
                    "Middle 80%",
                ];
                rows = (isBearing ? current.bearings : current.distances).map((v, i) => {
                    const m = v.measurement;
                    return [
                        (isBearing ? compass : distance)[i],
                        n(v.both),
                        n(v.flaggedPairs),
                        n(v.onlyA),
                        n(v.onlyB),
                        n(m.count),
                        db(m.count ? m.median : null),
                        m.count ? db(m.lower) + " to " + db(m.upper) : "—",
                    ];
                });
                break;
            }
            case "power":
                headings = ["Reported TX power (dBm)", "Both", "A only", "B only", "Median B − A"];
                rows = current.powers.map(({ dbm, stats }) => [
                    n(dbm),
                    n(stats.both),
                    n(stats.onlyA),
                    n(stats.onlyB),
                    db(stats.measurement.count ? stats.measurement.median : null),
                ]);
                break;
            case "paths":
                headings = ["Approx. km", "Bearing", "Both", "Flagged shared", "A only", "B only"];
                rows = current.paths.map((v) => [
                    n(v.km),
                    v.km ? n(v.bearing) + "°" : "—",
                    n(v.both),
                    n(v.flaggedPairs),
                    n(v.onlyA),
                    n(v.onlyB),
                ]);
                break;
            default: {
                const { first, values } = timeWindow(current);
                headings = [
                    "UTC bin start",
                    "Both",
                    "Flagged shared",
                    "A only",
                    "B only",
                    "Comparable time",
                    "Comparable share",
                    "Median B − A",
                ];
                rows = values.map((v, i) => [
                    stamp(first + i)
                        .slice(0, 19)
                        .replace("T", " "),
                    n(v.both),
                    n(v.flaggedPairs),
                    n(v.onlyA),
                    n(v.onlyB),
                    duration(v.comparableTicks),
                    comparablePercent(v.comparableTicks),
                    db(v.median),
                ]);
            }
        }
        const header = document.createElement("tr");
        headings.forEach((h) => header.append(Object.assign(cell("th", h), { scope: "col" })));
        details.querySelector("thead").replaceChildren(header);
        const body = document.createDocumentFragment();
        for (const [label, ...values] of rows) body.append(rowElement(label, values));
        details.querySelector("tbody").replaceChildren(body);
        details.querySelector(".table-wrap").hidden = !rows.length;
        details.querySelector(".no-chart-data").hidden = !!rows.length;
    }

    const stationSearch = document.getElementById("station-search");
    const stationOutcome = document.getElementById("station-outcome");
    const stationPath = document.getElementById("station-path");
    const stationPathControl = document.getElementById("station-path-control");
    const stationPathNote = document.getElementById("station-path-note");
    for (const [kind, heading, labels] of [
        ["bearing", "Bearing", compass],
        ["distance", "Distance", distance.map((label) => label + " km")],
    ]) {
        const group = document.createElement("optgroup");
        group.label = heading;
        labels.forEach((label, index) => group.append(new Option(label, `${kind}:${index}`)));
        stationPath.append(group);
    }
    const stationStatus = document.getElementById("station-results");
    const stationScrollHint = document.getElementById("station-scroll-hint");
    const stationList = document.getElementById("station-list");
    const stationBody = stationList.querySelector("tbody");
    const stationPages = document.getElementById("station-pages");
    const stationPrev = document.getElementById("station-prev");
    const stationNext = document.getElementById("station-next");
    const stationDetail = document.getElementById("station-decodes");
    const stationTitle = document.getElementById("station-decode-heading");
    const stationNote = document.getElementById("station-decode-note");
    const decodeBody = stationDetail.querySelector("tbody");
    const timelineSelection = document.getElementById("timeline-selection");
    const timelineSlot = document.getElementById("timeline-slot");
    const pageSize = 12;
    const stationName = (station) => station.callsign || "Unidentified transmitters";
    let stationPage = 0,
        sortedStations,
        matchingStations;

    function showSlot(decode, name) {
        selectedSlot = decode.slot;
        const offset = selectedSlot - data.start;
        const state = data.receiverIntervals.find(
            (interval) => interval.from <= offset && interval.until > offset,
        );
        const stamp = intervalStamp(offset).slice(0, 19);
        const status = state ? ` · Reported at slot start · A ${state.a.label} · B ${state.b.label}` : "";
        timelineSlot.textContent = `${name} · ${stamp} UTC${status}`;
        timelineSelection.hidden = false;
        plots.timeline.reading.textContent = "";
        redrawTimeline();
        timelineSelection.focus();
    }

    function clearSlot() {
        if (selectedSlot === undefined) return;
        selectedSlot = undefined;
        timelineSelection.hidden = true;
        redrawTimeline();
    }

    function redrawTimeline() {
        if (!supportsPlots) return;
        plots.timeline.reset();
        timeline(plots.timeline, current);
    }

    function showStation(station) {
        clearSlot();
        const name = stationName(station);
        const filter = stationOutcome.value;
        const includeA = filter === "onlyA" || filter === "exclusive" || filter === "all";
        const includeB = filter === "onlyB" || filter === "exclusive" || filter === "all";
        const total =
            (filter === "all" ? station.both : 0) +
            (includeA ? station.onlyA : 0) +
            (includeB ? station.onlyB : 0);
        const scope = selectedRange;
        const samples = scope
            ? [...station.decodes, ...station.laterExamples]
                  .filter((decode) => {
                      const bin = Math.floor((decode.slot - data.start) / data.binMilliseconds);
                      return bin >= scope.from && bin < scope.until;
                  })
                  .sort((a, b) => a.slot - b.slot)
            : station.decodes;
        const kept = { both: 0, onlyA: 0, onlyB: 0 };
        const decodes = samples.filter((decode) => {
            if (decode.snrB === null) return includeA && kept.onlyA++ < 12;
            if (decode.snrA === null) return includeB && kept.onlyB++ < 12;
            return filter === "all" && kept.both++ < 12;
        });
        stationTitle.textContent = name + " decodes";
        stationNote.textContent =
            `Showing ${n(decodes.length)} of ${n(total)} decodes for this filter.` +
            (decodes.length < total
                ? " The report includes a sample of up to 12 per outcome. The session CSVs contain all decodes."
                : "");
        decodeBody.replaceChildren(
            ...decodes.map((decode) => {
                const stamp = intervalStamp(decode.slot - data.start).slice(0, 19);
                const jump = button(stamp);
                jump.setAttribute("aria-label", `Show ${stamp} UTC on timeline`);
                jump.addEventListener("click", () => showSlot(decode, name));
                const outcome = decode.snrA === null ? "B only" : decode.snrB === null ? "A only" : "Both";
                const flags =
                    decode.lowA && decode.lowB ? "A and B" : decode.lowA ? "A" : decode.lowB ? "B" : "—";
                return rowElement(jump, [
                    outcome,
                    db(decode.snrA),
                    db(decode.snrB),
                    flags,
                    db(decode.measured ? decode.snrB - decode.snrA : null),
                    decode.message,
                ]);
            }),
        );
        stationDetail.hidden = false;
        stationTitle.focus();
    }

    function renderStationPage() {
        clearSlot();
        const start = stationPage * pageSize;
        const end = Math.min(start + pageSize, matchingStations.length);
        stationDetail.hidden = true;
        stationList.hidden = end === 0;
        stationScrollHint.hidden = end === 0;
        stationPages.hidden = matchingStations.length <= pageSize;
        stationPrev.disabled = start === 0;
        stationNext.disabled = end === matchingStations.length;
        stationStatus.textContent =
            end === 0
                ? "No station results match this selection."
                : `${n(start + 1)}–${n(end)} of ${n(matchingStations.length)} station results. Select a callsign to inspect its decodes.`;
        stationBody.replaceChildren(
            ...matchingStations.slice(start, end).map((station) => {
                const open = button(stationName(station));
                open.addEventListener("click", () => showStation(station));
                return rowElement(open, [
                    n(station.both),
                    n(station.onlyA),
                    n(station.onlyB),
                    db(station.median),
                    n(station.snrPairs),
                ]);
            }),
        );
    }

    function filterStations() {
        const query = stationSearch.value.trim().toUpperCase();
        const filter = stationOutcome.value;
        const pathValue = stationPath.value;
        const [kind, index] = pathValue.split(":");
        const pathMask = kind + "Mask";
        const bit = 1 << Number(index);
        stationPathNote.hidden = !pathValue;
        matchingStations = sortedStations.filter(
            (station) =>
                stationName(station).toUpperCase().includes(query) &&
                (filter === "all" ||
                    (filter === "exclusive" ? station.onlyA + station.onlyB : station[filter]) > 0) &&
                (!pathValue ||
                    station.time.some(
                        (bin) =>
                            bin[pathMask] & bit &&
                            (!selectedRange ||
                                (bin.index >= selectedRange.from && bin.index < selectedRange.until)),
                    )),
        );
        stationPage = 0;
        renderStationPage();
    }

    // The payload stores alternating SNR differences and counts. Merge counts before taking percentiles.
    function deltaFrequencies(bins) {
        const counts = new Map();
        for (const { deltaCounts } of bins) {
            for (let i = 0; i < deltaCounts.length; i += 2) {
                const db = deltaCounts[i];
                counts.set(db, (counts.get(db) ?? 0) + deltaCounts[i + 1]);
            }
        }
        return counts;
    }

    const rankedDeltas = (counts) => [...counts].sort(([a], [b]) => a - b);

    function percentileDelta(ranked, samples, fraction) {
        if (!samples) return null;
        const position = (samples - 1) * fraction;
        const lower = Math.floor(position),
            upper = Math.ceil(position);
        let reached = 0,
            left;
        for (const [db, count] of ranked) {
            reached += count;
            if (left === undefined && reached > lower) left = db;
            if (reached > upper) return left + (db - left) * (position - lower);
        }
        return null;
    }

    const middle80 = (ranked, samples) => [
        percentileDelta(ranked, samples, 0.1),
        percentileDelta(ranked, samples, 0.9),
    ];

    function summarizeRange(range) {
        const time = current.time.slice(range.from, range.until);
        const frequencies = deltaFrequencies(time);
        const outcomes = { aHigher: 0, equal: 0, bHigher: 0 };
        // Fold display tails at the same boundaries as the server; use the original counts for statistics.
        const limit = 12,
            limitWithTail = limit + 1;
        const frequenciesByBin = new Map();
        let radius = 2;
        for (const [db, count] of frequencies) {
            outcomes[db < 0 ? "aHigher" : db > 0 ? "bHigher" : "equal"] += count;
            const key = Math.max(-limitWithTail, Math.min(limitWithTail, db));
            frequenciesByBin.set(key, (frequenciesByBin.get(key) ?? 0) + count);
            radius = Math.max(radius, Math.abs(key));
        }
        const samples = outcomes.aHigher + outcomes.equal + outcomes.bHigher;
        const deltas = samples
            ? Array.from({ length: 2 * radius + 1 }, (_, i) => {
                  const db = i - radius;
                  return {
                      from: db < -limit ? null : db,
                      to: db > limit ? null : db,
                      count: frequenciesByBin.get(db) ?? 0,
                  };
              })
            : [];
        const ranked = rankedDeltas(frequencies);
        return {
            time,
            deltas,
            outcomes,
            medianDelta: percentileDelta(ranked, samples, 0.5),
            middle80: middle80(ranked, samples),
        };
    }

    function stationsInRange(range) {
        const stations = [];
        for (const station of current.stations) {
            const bins = station.time.filter((bin) => bin.index >= range.from && bin.index < range.until);
            if (!bins.length) continue;
            const frequencies = deltaFrequencies(bins);
            let snrPairs = 0;
            for (const count of frequencies.values()) snrPairs += count;
            stations.push({
                ...station,
                both: sum(bins, "both"),
                onlyA: sum(bins, "onlyA"),
                onlyB: sum(bins, "onlyB"),
                snrPairs,
                median: percentileDelta(rankedDeltas(frequencies), snrPairs, 0.5),
            });
        }
        return stations;
    }

    function drawPlot(plot, render, series) {
        if (!plot.canvas.clientWidth || !plot.canvas.clientHeight) return;
        plot.reset();
        render(plot, series);
        plot.canvas.classList.toggle("inspectable", plot.hits.length > 0);
    }

    function draw() {
        if (!supportsPlots) return;
        palette = readPalette();
        drawPlot(plots.delta, deltaHistogram, view);
        drawPlot(plots.timeline, timeline, current);
        drawRangeOverlay(drag?.preview ?? selectedRange);
        drawPlot(plots.scatter, scatter, current);
        drawPlot(plots.bearing, bearing, current);
        drawPlot(plots.paths, paths, current);
        drawPlot(plots.distance, distanceProfile, current);
        drawPlot(plots.passband, passband, current);
        drawPlot(plots.cycles, cycles, current);
        drawPlot(plots.offsets, offsets, current);
    }

    function updateFinding() {
        const both = sum(view.time, "both");
        const onlyA = sum(view.time, "onlyA");
        const onlyB = sum(view.time, "onlyB");
        const count = both + onlyA + onlyB;
        for (const [id, segment, value] of [
            ["both", "both", both],
            ["onlyA", "a", onlyA],
            ["onlyB", "b", onlyB],
        ]) {
            document.getElementById("series-" + id).textContent = n(value);
            const bar = document.getElementById("coverage-" + segment);
            bar.style.flexGrow = value;
            bar.hidden = value === 0;
        }
        document.getElementById("coverage-results").hidden = count === 0;
        const delta = view.medianDelta;
        const finding = document.getElementById("analysis-heading");
        if (!count) finding.textContent = "No qualifying decodes in this window.";
        else if (delta === null) finding.textContent = "No shared SNR comparison in this window.";
        else if (delta === 0) finding.textContent = "The setups tied at the median.";
        else {
            const better = delta > 0 ? setupB : setupA;
            const outcome = Math.abs(delta) <= 1 ? "edged ahead" : "reported higher SNR";
            finding.textContent = `${better} ${outcome} on shared signals.`;
        }
        document.getElementById("series-median").textContent = !count
            ? ""
            : onlyA === onlyB
              ? "Both setups decoded the same number of transmissions overall."
              : `${onlyA > onlyB ? setupA : setupB} decoded more transmissions overall.`;
        const medianValue = document.getElementById("series-delta");
        medianValue.textContent = db(delta);
        medianValue.dataset.side = comparisonSide(delta);
        document.getElementById("series-minutes").textContent = duration(sum(view.time, "comparableTicks"));
        const flagged = sum(view.time, "flaggedPairs");
        document.getElementById("series-confidence").textContent = n(flagged);
        document.getElementById("flagged-summary").hidden = flagged === 0;
        const { aHigher, equal, bHigher } = view.outcomes;
        const samples = aHigher + equal + bHigher;
        document.getElementById("series-samples").textContent = n(samples);
        document.getElementById("snr-middle").textContent = samples
            ? ` · Middle 80% ${view.middle80.map(db).join(" to ")}`
            : "";
        document.getElementById("delta-note").textContent = samples
            ? ""
            : "No shared decodes qualify for paired SNR statistics.";
        document.getElementById("delta-note").hidden = samples > 0;
        document.getElementById("snr-outcomes").hidden = samples === 0;
        document.getElementById("snr-a").textContent = n(aHigher);
        document.getElementById("snr-tie").textContent = n(equal);
        document.getElementById("snr-b").textContent = n(bHigher);
    }

    // The range filters the finding, histogram, and station results. Diagnostics and path plots keep band-wide context.
    function updateRange(range) {
        selectedRange = range;
        view = range ? summarizeRange(range) : fullView;
        selectedSlot = undefined;
        timelineSelection.hidden = true;
        const label = range
            ? `${boundaryStamp(range.from)} to ${boundaryStamp(range.until)} UTC`
            : "All comparable time";
        overviewWindow.textContent =
            data.series.length === 1 ? `${current.band} ${current.mode} · ${label}` : label;
        rangeStatus.textContent = range ? "The finding, SNR histogram, and stations use this range." : "";
        stationsWindow.textContent = label;
        stationsWindow.hidden = !range;
        pathsWindow.hidden = !range;
        sortedStations = (range ? stationsInRange(range) : [...current.stations]).sort(
            (a, b) =>
                b.onlyA + b.onlyB - (a.onlyA + a.onlyB) ||
                b.both - a.both ||
                stationName(a).localeCompare(stationName(b)),
        );
        filterStations();
        for (const plot of Object.values(plots)) if (plot !== plots.passband) plot.reading.textContent = "";
        updateFinding();
    }

    let fullView;

    function choose() {
        current = data.series[Number(picker.value)];
        const samples = Object.values(current.outcomes).reduce((total, count) => total + count, 0);
        fullView = { ...current, middle80: middle80(rankedDeltas(deltaFrequencies(current.time)), samples) };
        const coverage = document.getElementById("grid-coverage");
        const hasPaths = current.located > 0;
        coverage.hidden = !hasPaths;
        stationPathControl.hidden = !hasPaths;
        stationPath.value = "";
        document.getElementById("no-path-evidence").hidden = hasPaths;
        document.getElementById("geo-evidence").hidden = !hasPaths;
        coverage.textContent = `${n(current.located)} of ${n(current.total)} transmissions have usable paths.`;
        drag = undefined;
        const { first, values } = timeWindow(current);
        const count = values.length;
        rangeLimits = { from: first, until: first + count };
        const options = (offset) =>
            Array.from({ length: count }, (_, index) => {
                const bin = first + index + offset;
                return new Option(boundaryStamp(bin), bin);
            });
        rangeStart.replaceChildren(...options(0));
        rangeEnd.replaceChildren(...options(1));
        resetRange(false);
        const diagnostics = current.diagnostics;
        const bins = diagnostics.passband;
        passbandPicker.replaceChildren(...bins.map((bin, i) => new Option(audioLabel(bin), i)));
        passbandInspector.hidden = !bins.length;
        passbandSamples.open = false;
        passbandPicker.value = bins.reduce(
            (best, bin, i) => (diagnosticTotal(bin) > diagnosticTotal(bins[best]) ? i : best),
            0,
        );
        inspectPassband(false);
        const cycleSummary = diagnosticWindow(current).values;
        const totalCycles = sum(cycleSummary, "comparableCycles");
        const withDecodes = sum(cycleSummary, "activeCycles");
        const seconds = diagnostics.binMilliseconds / 1000;
        const aggregation = diagnostics.oneCyclePerBin
            ? `One ${n(seconds)} s cycle per bin.`
            : `${duration(diagnostics.binMilliseconds * 10_000)} UTC bins group multiple cycles when present.`;
        note(
            "cycles",
            `${n(totalCycles)} comparable cycles · ${n(totalCycles - withDecodes)} with zero decodes. ${aggregation}`,
        );
        draw();
        for (const details of tables) {
            if (details.dataset.chartData === "power") details.hidden = current.mode !== "WSPR";
            if (!details.hidden) updateTable(details);
        }
    }

    const rangeForm = document.getElementById("timeline-range");
    const rangeStart = document.getElementById("range-start");
    const rangeEnd = document.getElementById("range-end");
    const rangeStatus = document.getElementById("range-status");
    const overviewWindow = document.getElementById("overview-window");
    const stationsWindow = document.getElementById("stations-window");
    const pathsWindow = document.getElementById("paths-window");
    const rangeOverlay = document.getElementById("range-overlay");
    const timelineCanvas = plots.timeline.canvas;
    const deltaTable = document.getElementById("chart-delta-data");
    let rangeLimits, drag;

    function applyRange(from, until, drawSelection = true) {
        rangeStart.value = from;
        rangeEnd.value = until;
        rangeEnd.setCustomValidity("");
        const full = from === rangeLimits.from && until === rangeLimits.until;
        updateRange(full ? undefined : { from, until });
        if (supportsPlots && drawSelection) {
            drawPlot(plots.delta, deltaHistogram, view);
            redrawTimeline();
            drawRangeOverlay(selectedRange);
        }
        updateTable(deltaTable);
    }

    function resetRange(drawSelection = true) {
        applyRange(rangeLimits.from, rangeLimits.until, drawSelection);
    }

    function plotRangeBounds() {
        return { left: 46, right: plots.timeline.w - 15 };
    }

    function drawRangeOverlay(range) {
        rangeOverlay.hidden = !range;
        if (!range) return;
        const { left, right } = plotRangeBounds();
        const step = (right - left) / (rangeLimits.until - rangeLimits.from);
        rangeOverlay.style.left = left + step * (range.from - rangeLimits.from) + "px";
        rangeOverlay.style.width = step * (range.until - range.from) + "px";
    }

    function rangeBin(event) {
        const { left, right } = plotRangeBounds();
        const x = event.clientX - timelineCanvas.getBoundingClientRect().left - left;
        const bin =
            rangeLimits.from + Math.floor((x * (rangeLimits.until - rangeLimits.from)) / (right - left));
        return Math.max(rangeLimits.from, Math.min(rangeLimits.until - 1, bin));
    }

    // Pointer selection includes both touched bins, while the report's Until boundary is exclusive.
    function draggedRange(end) {
        return { from: Math.min(drag.from, end), until: Math.max(drag.from, end) + 1 };
    }

    rangeForm.addEventListener("submit", (event) => {
        event.preventDefault();
        const from = Number(rangeStart.value),
            until = Number(rangeEnd.value);
        if (from >= until) {
            rangeEnd.setCustomValidity("Choose an Until time after the From time.");
            rangeEnd.reportValidity();
            return;
        }
        applyRange(from, until);
    });
    for (const control of [rangeStart, rangeEnd])
        control.addEventListener("change", () => rangeEnd.setCustomValidity(""));
    document.getElementById("range-reset").addEventListener("click", () => resetRange());

    timelineCanvas.addEventListener("pointerdown", (event) => {
        if (!event.isPrimary || event.button !== 0) return;
        suppressTimelineClick = false;
        const bounds = timelineCanvas.getBoundingClientRect();
        const { left, right } = plotRangeBounds();
        const x = event.clientX - bounds.left,
            y = event.clientY - bounds.top;
        if (x < left || x > right || y < 23 || y > plots.timeline.h - 148) return;
        drag = { id: event.pointerId, x: event.clientX, from: rangeBin(event), moved: false };
    });
    timelineCanvas.addEventListener("pointermove", (event) => {
        if (drag?.id !== event.pointerId) return;
        if (!drag.moved) {
            if (Math.abs(event.clientX - drag.x) < 6) return;
            timelineCanvas.setPointerCapture(event.pointerId);
            drag.moved = true;
        }
        drag.preview = draggedRange(rangeBin(event));
        drawRangeOverlay(drag.preview);
    });
    timelineCanvas.addEventListener("pointerup", (event) => {
        if (drag?.id !== event.pointerId) return;
        const range = draggedRange(rangeBin(event));
        suppressTimelineClick = drag.moved;
        drag = undefined;
        if (suppressTimelineClick) applyRange(range.from, range.until);
    });
    for (const kind of ["pointercancel", "lostpointercapture", "pointerleave"]) {
        timelineCanvas.addEventListener(kind, (event) => {
            if (drag?.id !== event.pointerId || (kind === "pointerleave" && drag.moved)) return;
            drag = undefined;
            drawRangeOverlay(selectedRange);
        });
    }

    if (!data.series.length) return;
    root.classList.toggle("tables-only", !supportsPlots);
    data.series.forEach((series, i) => picker.add(new Option(series.band + " / " + series.mode, i)));
    picker.closest(".filter").hidden = data.series.length === 1;
    picker.value = data.series.reduce(
        (best, series, i) => (series.total > data.series[best].total ? i : best),
        0,
    );
    root.hidden = false;
    document.getElementById("chart-nav").hidden = false;
    document.getElementById("reception-nav").hidden = false;
    for (const [side, name] of [
        ["a", setupA],
        ["b", setupB],
    ]) {
        document.getElementById("coverage-label-" + side).textContent = name;
        document.getElementById("snr-label-" + side).textContent = name;
    }
    document.getElementById("diagnostics-nav").hidden = false;
    document.getElementById("stations-nav").hidden = false;
    picker.addEventListener("change", choose);
    passbandPicker.addEventListener("change", () => inspectPassband());
    stationSearch.addEventListener("input", filterStations);
    stationOutcome.addEventListener("change", filterStations);
    stationPath.addEventListener("change", filterStations);
    for (const [control, step] of [
        [stationPrev, -1],
        [stationNext, 1],
    ]) {
        control.addEventListener("click", () => {
            stationPage += step;
            renderStationPage();
            if (control.disabled) (step === 1 ? stationPrev : stationNext).focus();
        });
    }
    for (const details of tables) details.addEventListener("toggle", () => updateTable(details));
    // Layout and theme changes may arrive together. Redraw the canvases once per frame.
    let frame;
    const resize = () => {
        cancelAnimationFrame(frame);
        frame = requestAnimationFrame(draw);
    };
    if (typeof ResizeObserver === "function") {
        const observer = new ResizeObserver(resize);
        observer.observe(root.querySelector(".overview-grid"));
        for (const grid of root.querySelectorAll(".chart-grid")) observer.observe(grid);
    } else {
        window.addEventListener("resize", resize);
    }
    document.getElementById("additional-plots").addEventListener("toggle", resize);
    matchMedia("(prefers-color-scheme: dark)").addEventListener("change", resize);
    window.addEventListener("beforeprint", draw);
    window.addEventListener("afterprint", resize);
    choose();
})();
