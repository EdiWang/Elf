const focusTarget = document.querySelector('[data-oidc-errors]') ?? document.querySelector('[data-oidc-step-heading]');
focusTarget?.focus();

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
