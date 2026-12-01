// Colour theme menu in the navigation bar. The theme itself is applied by the small script in the
// layout's <head> (window.tb5Theme), so pages never flash the wrong colours while loading.
(() => {
    'use strict';

    const LABELS = { auto: 'Automatic', light: 'Light', dark: 'Dark' };
    const menu = document.getElementById('theme-menu');
    if (!menu || !window.tb5Theme) { return; }

    function show() {
        const choice = window.tb5Theme.get();
        document.getElementById('theme-current-icon').setAttribute('href', `#theme-${choice}`);
        document.getElementById('theme-current-label').textContent = LABELS[choice] ?? LABELS.auto;
        menu.setAttribute('aria-label', `Colour theme: ${LABELS[choice] ?? LABELS.auto}`);
        document.querySelectorAll('[data-theme-value]').forEach(item => {
            const on = item.dataset.themeValue === choice;
            item.classList.toggle('active', on);
            item.setAttribute('aria-pressed', String(on));
        });
    }

    document.querySelectorAll('[data-theme-value]').forEach(item => item.addEventListener('click', () => {
        window.tb5Theme.set(item.dataset.themeValue);
        show();
    }));
    window.addEventListener('storage', show); // changed in another tab

    show();
})();
