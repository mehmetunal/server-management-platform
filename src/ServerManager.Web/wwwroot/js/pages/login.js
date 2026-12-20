import { qs } from '../core/dom.js';
import { bindAjaxForm } from '../core/forms.js';

bindAjaxForm(qs('[data-login-form]'), {
    onSuccess: response => window.location.assign(response.data || '/')
});

const reveal = qs('[data-reveal-password]');
const password = qs('#Password');
reveal?.addEventListener('click', () => {
    const show = password.type === 'password';
    password.type = show ? 'text' : 'password';
    reveal.setAttribute('aria-pressed', String(show));
});
