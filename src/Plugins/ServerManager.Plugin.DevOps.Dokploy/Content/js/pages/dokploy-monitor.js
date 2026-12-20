import { on, qs, qsa, setBusy } from '@app/core/dom.js';
import { formatClock } from '@app/core/format.js';
import { getJson } from '@app/core/http.js';
import { onPageDispose } from '@app/core/page-scope.js';
import { dataset, lineOptions } from '@app/features/monitoring/charts.js';

const blue = '#367cff', pink = '#f03780';
const number = new Intl.NumberFormat('tr-TR', { maximumFractionDigits: 3 });
const memory = bytes => {
    const unit = bytes >= 2 ** 30 ? 30 : bytes >= 2 ** 20 ? 20 : bytes >= 1024 ? 10 : 0;
    return number.format(bytes / 2 ** unit) + ' ' + ['B', 'KiB', 'MiB', 'GiB'][unit / 10];
};
const percent = value => '%' + number.format(value);
const mb = value => number.format(value) + ' MB';
const metrics = {
    cpu: { labels: ['CPU'], format: percent, color: blue, limit: () => 100 },
    memory: { labels: ['Bellek'], format: memory, color: pink, limit: point => point.secondary },
    block: { labels: ['Okuma', 'Yazma'], format: mb },
    network: { labels: ['Gelen', 'Giden'], format: mb }
};

function renderMetric(card, points, charts) {
    const key = card.dataset.monitorMetric;
    const { labels, format, color, limit } = metrics[key];
    const reading = qs('[data-reading]', card);
    const plot = qs('.dokploy-plot', card);
    const bar = qs('progress', card);
    const last = points.at(-1);
    const maximum = last && limit?.(last);
    plot.hidden = !last;
    if (bar) bar.hidden = !maximum;
    if (!last) {
        reading.textContent = 'Dokploy bu ölçüm için veri göndermedi.';
        return;
    }
    if (maximum) {
        bar.max = maximum;
        bar.value = last.value;
    }
    if (color) {
        reading.textContent = 'Kullanılan ' + format(last.value);
        if (key === 'memory' && maximum) reading.textContent += ' / Limit ' + format(maximum);
    } else {
        reading.textContent = labels[0] + ' ' + format(last.value) + ' / ' + labels[1] + ' ' + format(last.secondary);
    }

    const clock = value => formatClock(new Date(value));
    const series = labels.map((label, index) => dataset(label, points.map(point => ({
        x: Date.parse(point.time), y: index ? point.secondary : point.value
    })), index ? pink : color ?? blue, true));
    const data = { datasets: series };
    const options = lineOptions({
        legend: true, max: maximum ? Math.max(maximum, ...points.map(p => p.value)) : undefined, tick: format,
        tooltip: {
            title: items => clock(items[0].parsed.x),
            label: ctx => ctx.dataset.label + ' · ' + format(ctx.parsed.y)
        }
    });
    options.scales.x.type = 'linear';
    options.scales.x.ticks.callback = clock;
    const start = Date.parse(points[0].time);
    options.scales.x.min = points.length === 1 ? start - 60000 : start;
    options.scales.x.max = Date.parse(last.time);
    const chart = charts.get(key);
    if (chart) {
        chart.data = data;
        chart.options = options;
        chart.update('none');
    } else {
        charts.set(key, new window.Chart(qs('canvas', card), { type: 'line', data, options }));
    }
}

export function initDokployMonitoring() {
    const dialog = qs('[data-monitor]');
    if (!dialog) return;
    const grid = qs('[data-monitor-grid]', dialog);
    const note = qs('[data-monitor-note]', dialog);
    const status = qs('[data-monitor-status]', dialog);
    const refresh = qs('[data-monitor-refresh]', dialog);
    const cards = qsa('[data-monitor-metric]', dialog);
    const charts = new Map();
    let timer, current;

    function reset() {
        current = null;
        clearInterval(timer);
        charts.forEach(chart => chart.destroy());
        charts.clear();
        grid.hidden = note.hidden = true;
        setBusy(refresh, false);
    }

    async function load(background = false) {
        if (!current || refresh.disabled || document.hidden) return;
        const selected = current;
        setBusy(refresh, true);
        try {
            const response = await getJson(selected.url, { background });
            if (selected !== current || !dialog.open) return;
            if (!response.isSuccess || !response.data || !window.Chart) {
                status.textContent = response.message || 'İzleme grafikleri yüklenemedi.';
                return;
            }
            const data = response.data;
            const latest = Math.max(...cards.map(card => Date.parse(data[card.dataset.monitorMetric]?.at(-1)?.time) || 0));
            grid.hidden = !latest;
            note.hidden = !data.memory?.length;
            if (!latest) {
                status.textContent = 'Dokploy bu servis için henüz izleme verisi göndermedi.';
                return;
            }
            const source = data.fromDocker ? 'Docker' : 'Dokploy';
            const stale = Date.now() - latest > 60000;
            status.textContent = source + ' · Son ölçüm ' + new Date(latest).toLocaleString('tr-TR')
                + (stale ? ' · Güncel veri alınamadı' : ' · 15 saniyede bir yenilenir');
            for (const card of cards) {
                const key = card.dataset.monitorMetric;
                let points = data[key] ?? [];
                if (data.fromDocker && points.length) {
                    // Seyrek geçmiş örneklerinin arasına bu pencerede alınan anlık ölçümleri ekle.
                    const samples = selected.samples[key] ??= new Map();
                    for (const point of points) samples.set(point.time, point);
                    points = [...samples.values()].sort((a, b) => Date.parse(a.time) - Date.parse(b.time)).slice(-240);
                    selected.samples[key] = new Map(points.map(p => [p.time, p]));
                }
                renderMetric(card, points, charts);
            }
        } finally {
            if (selected === current) setBusy(refresh, false);
        }
    }

    on(document, 'click', '[data-monitor-open]', (_, button) => {
        reset();
        current = { url: button.dataset.url, samples: {} };
        qs('[data-monitor-name]', dialog).textContent = button.dataset.name;
        status.textContent = 'Ölçümler alınıyor…';
        dialog.showModal();
        dialog.scrollTop = 0;
        load();
        timer = setInterval(() => load(true), 15000);
    });
    refresh.addEventListener('click', () => load());
    qs('[data-monitor-close]', dialog).addEventListener('click', () => dialog.close());
    dialog.addEventListener('close', reset);
    onPageDispose(reset);
}
