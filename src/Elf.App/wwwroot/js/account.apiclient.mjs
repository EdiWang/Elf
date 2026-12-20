import { apiRequest } from './apiClient.base.mjs';

export function updateAccount(data) {
    return apiRequest('api/account', {
        method: 'PUT', data, showError: false,
        successMessage: data.newPassword ? 'Password changed successfully.' : 'Username updated successfully.'
    });
}

export function resetAuthenticator(data) {
    return apiRequest('api/account/reset-authenticator', { method: 'POST', data, showError: false });
}
