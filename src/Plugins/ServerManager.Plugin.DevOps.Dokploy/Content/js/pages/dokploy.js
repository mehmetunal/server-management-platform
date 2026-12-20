import { initDokployMonitoring } from './dokploy-monitor.js';
import { createRemotePanels } from '@app/components/remote-panels.js';
import { element, on, qs, setBusy } from '@app/core/dom.js';
import { formatClock } from '@app/core/format.js';
import { navigate } from '@app/core/navigation.js';
import { bindAjaxForm, clearErrors } from '@app/core/forms.js';
import { failureMessage, getHtml, postForm } from '@app/core/http.js';
import { notify } from '@app/core/notify.js';
import { initServerPage } from '@app/features/servers/server-page.js';

const updated = qs('[data-panel-updated]');

const editor = qs('[data-dokploy-settings]');
const editButton = qs('[data-edit-dokploy]');
if (editor && editButton) {
    const toggleEditor = open => {
        if (editor.dataset.submitting === 'true') return;
        editor.hidden = !open;
        editButton.setAttribute('aria-expanded', String(open));
        if (open) {
            editor.elements.BaseUrl.focus();
        } else {
            editor.reset();
            clearErrors(editor);
            editButton.focus();
        }
    };

    editButton.addEventListener('click', () => toggleEditor(editor.hidden));
    qs('[data-cancel-dokploy]', editor).addEventListener('click', () => toggleEditor(false));
    editor.addEventListener('keydown', event => {
        if (event.key === 'Escape') toggleEditor(false);
    });
    bindAjaxForm(editor, {
        onSuccess: response => {
            editor.reset();
            if (editor.isConnected) navigate(editor.dataset.indexUrl, response.message);
        }
    });
}

async function loadProjects(button) {
    const target = qs('[data-projects-panel]');
    if (!target) return;
    button ??= qs('[data-projects-refresh]', target.parentElement);
    const stamp = qs('[data-projects-updated]', target.parentElement);
    setBusy(button, true);
    try {
        const response = await getHtml(target.dataset.url);
        if (!target.isConnected) return;
        if (stamp) stamp.textContent = '';
        if (response.ok || response.status === 404) {
            const closed = new Set(Array.from(target.querySelectorAll('[data-project-id]:not([open])'), el => el.dataset.projectId));
            target.innerHTML = response.html;
            for (const project of target.querySelectorAll('[data-project-id]')) {
                if (closed.has(project.dataset.projectId)) project.open = false;
            }
            if (stamp && target.querySelector('[data-project-id]')) stamp.textContent = `Güncellendi: ${formatClock()}`;
        } else if (response.status !== 401) {
            target.replaceChildren(element('p', 'panel-body text-sm text-red-600 dark:text-red-400', response.message || 'Projeler alınamadı.'));
        }
    } finally {
        setBusy(button, false);
    }
}

const panels = createRemotePanels({
    onLoaded: () => {
        if (updated) updated.textContent = `Güncellendi: ${formatClock()}`;
        loadProjects();
    }
});

async function reloadPanels(button) {
    setBusy(button, true);
    try {
        await panels.reload();
    } finally {
        setBusy(button, false);
    }
}

async function runHealthCheck(button) {
    setBusy(button, true, 'Kontrol ediliyor…');
    try {
        const response = await postForm(button.dataset.url);
        if (!response.isSuccess) {
            notify.error(failureMessage(response, 'Sağlık kontrolü yapılamadı.'));
            return;
        }
        if (response.data?.isHealthy) notify.success(response.message || 'Dokploy çalışıyor.');
        else notify.warning(response.message || 'Dokploy sorunlu görünüyor.');
        await panels.reload();
    } finally {
        setBusy(button, false);
    }
}

initDokployMonitoring();
initServerPage({ onActionSuccess: () => panels.reload() });
on(document, 'click', '[data-panel-refresh]', (event, button) => reloadPanels(button));
on(document, 'click', '[data-health-check]', (event, button) => runHealthCheck(button));
on(document, 'click', '[data-projects-refresh]', (event, button) => loadProjects(button));
