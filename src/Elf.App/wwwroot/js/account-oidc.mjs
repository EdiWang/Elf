const openers = document.querySelectorAll('[data-oidc-dialog]');
for (const opener of openers) {
    const dialog = document.getElementById(opener.dataset.oidcDialog);
    opener.addEventListener('click', () => dialog.show());
    dialog.addEventListener('toggle', event => {
        if (event.detail?.newState === 'open') {
            dialog.dataset.dialogOpen = 'true';
            (dialog.querySelector('[data-oidc-errors]') ?? dialog.querySelector('fluent-text-input')).focus();
        } else if (event.detail?.newState === 'closed') {
            dialog.dataset.dialogOpen = 'false';
            dialog.querySelector('form').reset();
            dialog.querySelector('[data-oidc-errors]')?.remove();
            opener.focus();
        }
    });
}

const retryDialog = document.querySelector('[data-oidc-reopen="true"]');
if (retryDialog) {
    customElements.whenDefined('fluent-dialog').then(() => retryDialog.show());
} else {
    const focusTarget = document.querySelector('[data-oidc-errors]') ?? document.querySelector('[data-oidc-step-heading]');
    focusTarget?.focus();
}

const copyButton = document.getElementById('oidc-copy-callback');
copyButton?.addEventListener('click', async () => {
    const input = document.getElementById('oidc-callback');
    const status = document.getElementById('oidc-copy-status');
    try {
        await navigator.clipboard.writeText(input.value);
        status.textContent = 'Callback URL copied.';
    } catch {
        input.focus();
        input.select();
        status.textContent = 'Select and copy the callback URL.';
    }
});
