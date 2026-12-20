/**
 * Tek satırlık sekme şeridi (.tab-list): aktif sekmeyi görünür alana getirir,
 * taşan kenarları soldurur ve dikey tekerleği yatay kaydırmaya çevirir.
 */
const scrollingTabs = '.tab-list:not(.server-tabs)';

function updateFade(list) {
    const max = list.scrollWidth - list.clientWidth;
    list.classList.toggle('fade-start', max > 1 && list.scrollLeft > 1);
    list.classList.toggle('fade-end', max > 1 && list.scrollLeft < max - 1);
}

export function revealActiveTabs(root = document) {
    root.querySelectorAll(scrollingTabs).forEach(list => {
        const active = list.querySelector('.tab.is-active');
        if (active && list.scrollWidth > list.clientWidth) {
            list.scrollLeft = active.offsetLeft - (list.clientWidth - active.offsetWidth) / 2;
        }
        updateFade(list);
    });
}

export function initTabStrips() {
    // Sunucu başlığı sekme geçişinde veya veri yenilenince değişebilir.
    document.documentElement.classList.add('has-tab-toggle');
    document.addEventListener('click', event => {
        const toggle = event.target instanceof Element && event.target.closest('.server-tabs-toggle');
        if (toggle) toggle.setAttribute('aria-expanded', String(toggle.getAttribute('aria-expanded') !== 'true'));
    });
    document.addEventListener('keydown', event => {
        if (event.key !== 'Escape' || !(event.target instanceof Element)) return;
        const toggle = event.target.closest('.server-tabs')?.querySelector('.server-tabs-toggle[aria-expanded="true"]');
        if (toggle) {
            toggle.setAttribute('aria-expanded', 'false');
            toggle.focus();
        }
    });

    document.addEventListener('wheel', event => {
        const list = event.target instanceof Element ? event.target.closest(scrollingTabs) : null;
        if (!list || list.scrollWidth <= list.clientWidth) return;
        if (Math.abs(event.deltaY) <= Math.abs(event.deltaX)) return;
        event.preventDefault();
        list.scrollLeft += event.deltaY;
    }, { passive: false });
    document.addEventListener('scroll', event => {
        if (event.target instanceof Element && event.target.matches(scrollingTabs)) updateFade(event.target);
    }, { capture: true, passive: true });
    window.addEventListener('resize', () => document.querySelectorAll(scrollingTabs).forEach(updateFade), { passive: true });
    revealActiveTabs();
}
