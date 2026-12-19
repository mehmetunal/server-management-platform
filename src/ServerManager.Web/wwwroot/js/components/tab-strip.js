/**
 * Tek satırlık sekme şeridi (.tab-list): aktif sekmeyi görünür alana getirir,
 * taşan kenarları soldurur ve dikey tekerleği yatay kaydırmaya çevirir.
 */
function updateFade(list) {
    const max = list.scrollWidth - list.clientWidth;
    list.classList.toggle('fade-start', max > 1 && list.scrollLeft > 1);
    list.classList.toggle('fade-end', max > 1 && list.scrollLeft < max - 1);
}

export function revealActiveTabs(root = document) {
    root.querySelectorAll('.tab-list').forEach(list => {
        const active = list.querySelector('.tab.is-active');
        if (active && list.scrollWidth > list.clientWidth) {
            list.scrollLeft = active.offsetLeft - (list.clientWidth - active.offsetWidth) / 2;
        }
        updateFade(list);
    });
}

export function initTabStrips() {
    document.addEventListener('wheel', event => {
        const list = event.target instanceof Element ? event.target.closest('.tab-list') : null;
        if (!list || list.scrollWidth <= list.clientWidth) return;
        if (Math.abs(event.deltaY) <= Math.abs(event.deltaX)) return;
        event.preventDefault();
        list.scrollLeft += event.deltaY;
    }, { passive: false });
    document.addEventListener('scroll', event => {
        if (event.target instanceof Element && event.target.matches('.tab-list')) updateFade(event.target);
    }, { capture: true, passive: true });
    window.addEventListener('resize', () => document.querySelectorAll('.tab-list').forEach(updateFade), { passive: true });
    revealActiveTabs();
}
