import { Alpine } from './alpine-init.mjs';
import { updateAccount, resetAuthenticator } from './account.apiclient.mjs';
import { createDialogController } from './dialogService.mjs';
import { error } from './toastService.mjs';

function setError(field, message = '') {
    if (message) field.setAttribute('aria-invalid', 'true');
    else field.removeAttribute('aria-invalid');
    field.nextElementSibling.textContent = message;
}

Alpine.data('accountManager', () => ({
    action: '',
    busy: false,
    unchanged: false,

    init() {
        for (const field of this.$root.querySelectorAll('.account-editor fluent-text-input')) {
            field.addEventListener('input', () => setError(field));
        }
    },

    openDialog(action) {
        if (this.busy) return;
        this.action = action;
        this.unchanged = action === 'rename';
        const dialog = this.$refs[action];
        const first = dialog.querySelector('fluent-text-input');
        if (this.unchanged) first.value = this.$refs.username.textContent;
        createDialogController(dialog).show();
        this.$nextTick(() => {
            first.focus();
            if (this.unchanged) first.select?.();
        });
    },

    clearForm(dialog) {
        for (const field of dialog.querySelectorAll('fluent-text-input')) {
            field.value = '';
            setError(field);
        }
    },

    async save() {
        if (this.busy || this.unchanged) return;
        const dialog = this.$refs[this.action];
        const fields = Object.fromEntries(Array.from(dialog.querySelectorAll('fluent-text-input'),
            field => [field.name, field]));
        for (const field of Object.values(fields)) setError(field);
        const username = fields.username?.value.trim() ?? this.$refs.username.textContent;
        const currentPassword = fields.currentPassword.value;
        const newPassword = fields.newPassword?.value ?? null;

        if (fields.username && (username.length < 2 || username.length > 64)) {
            setError(fields.username, 'Username must be 2–64 characters.');
        }
        if (!currentPassword.trim() || currentPassword.length < 8 || currentPassword.length > 128) {
            setError(fields.currentPassword, 'Enter your current password (8–128 characters).');
        }
        if (fields.newPassword) {
            if (!newPassword.trim() || newPassword.length < 8 || newPassword.length > 128) {
                setError(fields.newPassword, 'Enter a new password with 8–128 characters.');
            }
            if (newPassword !== fields.confirmPassword.value) {
                setError(fields.confirmPassword, 'Passwords do not match.');
            }
        }
        const invalid = dialog.querySelector('[aria-invalid="true"]');
        if (invalid) {
            invalid.focus();
            return;
        }

        this.busy = true;
        try {
            if (this.action === 'reset') {
                await resetAuthenticator({ currentPassword });
                window.location.assign(new URL('auth/signin', document.baseURI));
                return;
            }
            await updateAccount({ username, currentPassword, newPassword });
            this.$refs.username.textContent = username;
            createDialogController(dialog).hide();
        } catch (err) {
            if (err.message === 'Current password is invalid.') {
                setError(fields.currentPassword, err.message);
                fields.currentPassword.focus();
            } else {
                error('Could not save account settings. Please try again.');
            }
        } finally {
            this.busy = false;
        }
    }
}));
