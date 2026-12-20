import { startAutoRefresh } from '../components/auto-refresh.js';
import { on, qs, qsa } from '../core/dom.js';
import { getJson } from '../core/http.js';
import { onPageDispose } from '../core/page-scope.js';
import { createChartGroups } from '../features/monitoring/charts.js';
import { startLiveUpdates } from '../features/monitoring/live.js';

const [chart] = createChartGroups(drawSparklines);
const fleet = qs('[data-live-fleet]');

function drawSparklines(series) {
    for (const line of qsa('[data-spark]')) {
        const values = series[line.dataset.spark] ?? [];
        const area = qs('[data-area]', line.parentElement);
        if (values.length < 2) {
            line.removeAttribute('d');
            area.removeAttribute('d');
            continue;
        }

        const min = Math.min(...values);
        const span = Math.max(1, Math.max(...values) - min);
        const points = values.map((v, i) => {
            const x = 120 * i / (values.length - 1);
            const y = 36 - 32 * (v - min) / span;
            return x.toFixed(2) + ' ' + y.toFixed(2);
        });
        const path = 'M' + points.join(' L');
        line.setAttribute('d', path);
        area.setAttribute('d', path + ' V40 H0 Z');
    }
}

function drawStatus() {
    const total = Number(qs('[data-live-dashboard="totalServers"]').textContent);
    let offset = 0;
    for (const arc of qsa('.health-ring [data-status]')) {
        const count = Number(qs(`[data-live-dashboard="${arc.dataset.status}"]`).textContent);
        const size = total ? 100 * count / total : 0;
        const gap = size === 100 ? 0 : Math.min(size * .15, .9);
        arc.setAttribute('stroke-dasharray', `${size - gap} 100`);
        arc.setAttribute('stroke-dashoffset', -offset);
        offset += size;
    }
}

drawStatus();

on(document, 'click', '[data-fleet-range]', (_, button) => {
    if (!chart || button.getAttribute('aria-pressed') === 'true') return;
    for (const item of qsa('[data-fleet-range]'))
        item.setAttribute('aria-pressed', String(item === button));
    chart.setSource(button.dataset.fleetRange, true);
});

// Sürekli olay akışında da özet güncellensin. Geçmiş serisi en sık 30 saniyede bir okunur.
let pending = false;
let closed = false;
let timer;
let lastSeries = Date.now();
async function refreshSummary() {
    if (pending || document.hidden) return;
    pending = true;
    const response = await getJson(fleet.dataset.dashboardUrl, { background: true });
    pending = false;
    if (closed || !response.isSuccess || !response.data) return;
    qsa('[data-live-dashboard]').forEach(element => {
        const value = response.data[element.dataset.liveDashboard];
        if (value !== undefined && value !== null) element.textContent = value;
    });
    drawStatus();
    if (Date.now() - lastSeries >= 30000) {
        lastSeries = Date.now();
        chart?.refresh();
    }
}

startLiveUpdates({
    onUpdate() {
        if (timer || closed) return;
        timer = setTimeout(() => {
            timer = null;
            refreshSummary();
        }, 3000);
    }
});

// Sunucu görüntüleme izni olmayan hesaplar hub'a bağlanamaz.
startAutoRefresh(refreshSummary, 60000);
onPageDispose(() => {
    closed = true;
    clearTimeout(timer);
});
