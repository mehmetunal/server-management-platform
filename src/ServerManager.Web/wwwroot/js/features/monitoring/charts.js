import { qsa } from '../../core/dom.js';
import { getJson } from '../../core/http.js';
import { formatBytes, formatNumber } from '../../core/format.js';
import { onPageDispose } from '../../core/page-scope.js';

export const COLORS = {
    cpu: '#3879fa',
    memory: '#9662ed',
    disk: '#0eb499',
    rx: '#0ea5e9',
    tx: '#ec4899',
    load: '#e99c32'
};

const PERCENT_CHARTS = new Set(['cpu', 'memory', 'disk', 'fleet']);

function themeColors() {
    return document.documentElement.classList.contains('dark')
        ? { text: '#aaa', grid: 'rgba(255, 255, 255, 0.08)' }
        : { text: '#64748b', grid: 'rgba(100, 116, 139, 0.12)' };
}

export function dataset(label, data, color, fill) {
    const count = data?.length ?? 0;
    let gradient, top, bottom;
    function wash({ chart }) {
        const area = chart.chartArea;
        if (!area) return 'transparent';
        if (!gradient || top !== area.top || bottom !== area.bottom) {
            ({ top, bottom } = area);
            gradient = chart.ctx.createLinearGradient(0, top, 0, bottom);
            gradient.addColorStop(0, color + '4d');
            gradient.addColorStop(1, color + '02');
        }
        return gradient;
    }
    return {
        label,
        data,
        borderColor: color,
        backgroundColor: fill ? wash : color,
        pointBackgroundColor: color,
        pointBorderColor: color,
        borderWidth: 2,
        pointRadius: count > 0 && count <= 30 ? 2.5 : 0,
        pointHoverRadius: 4,
        pointHoverBorderColor: '#ffffff',
        pointHoverBorderWidth: 2,
        cubicInterpolationMode: 'monotone',
        fill
    };
}

function buildDatasets(key, series) {
    switch (key) {
        case 'cpu': return [dataset('CPU', series.cpu, COLORS.cpu, true)];
        case 'memory': return [dataset('RAM', series.memory, COLORS.memory, true)];
        case 'disk': return [dataset('Disk', series.disk, COLORS.disk, true)];
        case 'network': return [dataset('Gelen', series.rx, COLORS.rx, false), dataset('Giden', series.tx, COLORS.tx, false)];
        case 'load': return [dataset('Load (1 dk)', series.load, COLORS.load, true)];
        case 'fleet': return [
            dataset('CPU', series.cpu, COLORS.cpu, true),
            dataset('RAM', series.memory, COLORS.memory, true),
            dataset('Disk', series.disk, COLORS.disk, true)
        ];
        default: return [];
    }
}

function formatValue(key, value) {
    if (key === 'network') return `${formatBytes(value)}/s`;
    if (PERCENT_CHARTS.has(key)) return `%${formatNumber(value)}`;
    return formatNumber(value);
}

/** Tooltip'te yüzdenin yanına kullanılan miktarı ekler (ör. "%24,5 · 3,9 GB", "%40 · 1,6 çekirdek"). */
function formatTooltipValue(key, value, totals) {
    const text = formatValue(key, value);
    if (key === 'cpu' && totals.cpuThreads > 0) return `${text} · ${formatNumber((value * totals.cpuThreads) / 100)} çekirdek`;
    if (key === 'memory' && totals.memory > 0) return `${text} · ${formatBytes((value * totals.memory) / 100)}`;
    if (key === 'disk' && totals.disk > 0) return `${text} · ${formatBytes((value * totals.disk) / 100)}`;
    return text;
}

function chartOptions(key, totals) {
    return lineOptions({
        legend: key === 'network' || key === 'fleet',
        max: PERCENT_CHARTS.has(key) ? 100 : undefined,
        tick: value => formatValue(key, value),
        tooltip: { label: context => `${context.dataset.label}: ${formatTooltipValue(key, context.parsed.y, totals)}` }
    });
}

export function lineOptions({ legend, max, tick, tooltip }) {
    const colors = themeColors();
    return {
        responsive: true,
        maintainAspectRatio: false,
        animation: window.matchMedia('(prefers-reduced-motion: reduce)').matches
            ? false : { duration: 680, easing: 'easeOutQuart' },
        interaction: { mode: 'index', intersect: false },
        plugins: {
            legend: {
                display: legend,
                position: 'bottom',
                labels: { color: colors.text, padding: 18, boxWidth: 8, boxHeight: 8, usePointStyle: true }
            },
            tooltip: {
                backgroundColor: '#202020', padding: 12, cornerRadius: 10,
                usePointStyle: true, boxPadding: 5, bodySpacing: 6,
                callbacks: tooltip
            }
        },
        scales: {
            x: {
                border: { display: false },
                ticks: { color: colors.text, maxTicksLimit: 6, maxRotation: 0, autoSkip: true, autoSkipPadding: 20 },
                grid: { display: false }
            },
            y: {
                border: { display: false },
                beginAtZero: true,
                max,
                ticks: { color: colors.text, maxTicksLimit: 6, callback: tick },
                grid: { color: colors.grid }
            }
        }
    };
}

function createGroup(container, onSeries) {
    let requestId = 0;
    let renderedUrl;
    let closed = false;
    // Toplamlar son ölçümden gelir; geçmiş noktalardaki miktar, yüzde × güncel toplam olarak gösterilir.
    const totals = {
        cpuThreads: Number(container.dataset.cpuThreads) || 0,
        memory: Number(container.dataset.memoryTotal) || 0,
        disk: Number(container.dataset.diskTotal) || 0
    };
    const group = {
        url: container.dataset.seriesUrl,
        live: container.dataset.liveRange === 'true',
        totals,
        charts: qsa('[data-metric-chart]', container).map(canvas => {
            const key = canvas.dataset.metricChart;
            return {
                key,
                chart: new window.Chart(canvas, { type: 'line', data: { labels: [], datasets: buildDatasets(key, {}) }, options: chartOptions(key, totals) }),
                empty: canvas.parentElement.querySelector('[data-chart-empty]')
            };
        })
    };

    group.refresh = async () => {
        const id = ++requestId;
        const response = await getJson(group.url, { background: true });
        if (closed || id !== requestId) return;
        const series = response.isSuccess ? response.data ?? {} : {};
        const labels = series.labels ?? [];
        const animate = labels.length > 0 && renderedUrl !== group.url;
        renderedUrl = labels.length ? group.url : undefined;
        group.charts.forEach(({ key, chart, empty }) => {
            chart.data.labels = labels;
            chart.data.datasets = buildDatasets(key, series);
            chart.update(animate ? undefined : 'none');
            if (!empty) return;
            empty.textContent = response.isSuccess ? 'Bu aralık için veri yok.' : 'Grafik verisi alınamadı.';
            empty.hidden = labels.length > 0;
        });
        onSeries?.(series);
    };

    group.setSource = (url, live) => {
        group.url = url;
        group.live = live;
        return group.refresh();
    };

    group.refresh();
    group.close = () => { closed = true; };
    return group;
}

/** [data-metric-charts] gruplarını oluşturur; tema değişince eksen renkleri güncellenir. */
export function createChartGroups(onSeries) {
    if (!window.Chart) return [];
    const groups = qsa('[data-metric-charts]').map(container => createGroup(container, onSeries));
    const observer = groups.length
        ? new MutationObserver(() => groups.forEach(group => group.charts.forEach(({ key, chart }) => {
            chart.options = chartOptions(key, group.totals);
            chart.update('none');
        })))
        : null;
    observer?.observe(document.documentElement, { attributes: true, attributeFilter: ['class'] });
    onPageDispose(() => {
        observer?.disconnect();
        groups.forEach(group => {
            group.close();
            group.charts.forEach(({ chart }) => chart.destroy());
        });
    });
    return groups;
}
