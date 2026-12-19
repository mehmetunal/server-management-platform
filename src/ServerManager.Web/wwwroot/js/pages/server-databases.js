import { on, qs, qsa, setBusy } from '../core/dom.js';
import { onPageDispose } from '../core/page-scope.js';
import { copyText } from '../features/managed-services/password.js';
import { initServerPage } from '../features/servers/server-page.js';

initServerPage();

const form = qs('[data-db-form]');
const engine = qs('#Engine');

// MySQL'e özgü host alanı yalnızca MySQL seçiliyken görünür.
function syncEngineFields() {
    const mysql = engine?.value === 'MySql';
    qsa('[data-mysql-only]').forEach(field => { field.hidden = !mysql; });
}
engine?.addEventListener('change', syncEngineFields);
syncEngineFields();

form?.addEventListener('submit', () => setBusy(qs('[data-db-submit]', form), true));

// Bellek sınırı: değer girilince onay kutusu görünür ve zorunlu olur; boşsa yalnızca durum okunur.
const memoryInput = qs('[data-memory-input]');
const memoryConfirm = qs('[data-memory-confirm]');
function syncMemoryConfirm() {
    if (!memoryInput || !memoryConfirm) return;
    const filled = memoryInput.value.trim() !== '';
    memoryConfirm.hidden = !filled;
    const box = qs('input[type="checkbox"]', memoryConfirm);
    if (box) box.required = filled;
    const label = qs('[data-memory-submit-label]');
    if (label) label.textContent = filled ? 'Sınırı uygula' : 'Durumu göster';
}
memoryInput?.addEventListener('input', syncMemoryConfirm);
syncMemoryConfirm();

on(document, 'click', '[data-copy]', (event, button) => copyText(button.dataset.copy));

on(document, 'click', '[data-secret-toggle]', (event, button) => {
    const value = qs('[data-secret-value]', button.closest('.db-secret-row'));
    if (!value) return;
    const shown = value.dataset.shown === 'true';
    value.textContent = shown ? '••••••••••••••••' : value.dataset.secret;
    value.dataset.shown = shown ? 'false' : 'true';
});

// Sayfadan ayrılınca (yumuşak geçiş dahil) parola DOM'dan silinir.
onPageDispose(() => qsa('[data-secret], [data-copy]').forEach(node => {
    delete node.dataset.secret;
    delete node.dataset.copy;
}));
