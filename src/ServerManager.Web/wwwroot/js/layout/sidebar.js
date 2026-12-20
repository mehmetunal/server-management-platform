import { on, qs, qsa } from '../core/dom.js';

const STORAGE_KEY = 'sm-sidebar';
const SCROLL_KEY = 'sm-sidebar-scroll';
const desktopQuery = window.matchMedia('(min-width: 1024px)');

export function initSidebar() {
    const sidebar = qs('[data-sidebar]');
    const overlay = qs('[data-sidebar-overlay]');
    if (!sidebar || !overlay || !qs('[data-sidebar-toggle]')) return;

    const nav = qs('[data-sidebar-nav]', sidebar);
    const search = qs('[data-nav-search]', sidebar);
    const links = qsa('a.nav-link', nav);
    const groups = qsa('.nav-group', nav);
    for (const button of groups) {
        button.addEventListener('click', () => {
            const expanded = button.getAttribute('aria-expanded') !== 'true';
            button.setAttribute('aria-expanded', String(expanded));
            localStorage.setItem('sm-' + button.getAttribute('aria-controls'), expanded ? 'open' : 'closed');
        });
    }

    const normalize = value => value.toLocaleLowerCase('tr').normalize('NFD')
        .replace(/\p{M}/gu, '').replaceAll('ı', 'i');
    const filter = () => {
        const query = normalize(search.value.trim());
        nav.classList.toggle('is-filtering', !!query);
        for (const link of links) {
            const heading = link.closest('.nav-section')?.querySelector('.nav-group');
            link.hidden = !normalize(link.textContent).includes(query) && !normalize(heading?.textContent ?? '').includes(query);
        }
        qs('[data-nav-empty]', nav).hidden = links.some(link => !link.hidden);
        nav.scrollTop = 0;
    };
    search.addEventListener('input', filter);
    search.addEventListener('keydown', event => {
        if (event.key === 'Enter' && search.value.trim()) links.find(link => !link.hidden)?.click();
    });

    const collapsed = () => localStorage.getItem(STORAGE_KEY) === 'collapsed';

    const paint = () => {
        const desktop = desktopQuery.matches;
        const overlayOpen = !desktop && sidebar.classList.contains('is-open');
        const compact = desktop ? collapsed() : !overlayOpen;

        document.documentElement.classList.toggle('sidebar-collapsed', collapsed());
        sidebar.classList.toggle('is-open', overlayOpen);
        overlay.classList.toggle('is-open', overlayOpen);
        if (compact && search.value) {
            search.value = '';
            filter();
        }
        const label = compact ? 'Menüyü aç' : 'Menüyü kapat';
        qsa('[data-sidebar-toggle]').forEach(toggle => {
            toggle.setAttribute('aria-expanded', compact ? 'false' : 'true');
            toggle.title = label;
            toggle.setAttribute('aria-label', label);
            toggle.dataset.tooltip = label;
        });
    };

    on(document, 'click', '[data-sidebar-toggle]', () => {
        if (desktopQuery.matches)
            localStorage.setItem(STORAGE_KEY, collapsed() ? 'expanded' : 'collapsed');
        else
            sidebar.classList.toggle('is-open');
        paint();
    });

    overlay.addEventListener('click', () => {
        sidebar.classList.remove('is-open');
        paint();
    });

    desktopQuery.addEventListener('change', () => {
        sidebar.classList.remove('is-open');
        paint();
    });

    // Menü kaydırma konumu sayfa geçişinde korunur (geri yükleme: _Sidebar.cshtml).
    const saveScroll = () => { if (nav) sessionStorage.setItem(SCROLL_KEY, String(Math.round(nav.scrollTop))); };
    window.addEventListener('pagehide', saveScroll);

    links.forEach(link => link.addEventListener('click', () => {
        saveScroll();
        if (!desktopQuery.matches) {
            sidebar.classList.remove('is-open');
            paint();
        }
    }));

    paint();
}
