import { apiRequest } from './apiClient.base.mjs';

export function getAccount() {
    return apiRequest('api/account');
}

export function updateAccount(data) {
    return apiRequest('api/account', { method: 'PUT', data, successMessage: 'Account updated successfully' });
}

export function resetAuthenticator(data) {
    return apiRequest('api/account/reset-authenticator', {
        method: 'POST', data, successMessage: 'Authenticator reset successfully'
    });
}
