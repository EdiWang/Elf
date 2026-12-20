import { success, error } from './toastService.mjs';

export async function apiRequest(url, { method = 'GET', params, data, successMessage, showError = true } = {}) {
    const query = new URLSearchParams(params);
    if (query.size) url += `?${query}`;

    const headers = {};
    if (data !== undefined) headers['Content-Type'] = 'application/json';
    if (method !== 'GET') {
        const token = document.querySelector('#antiforgeryTokenHost input[name="__RequestVerificationToken"]')
            ?? document.querySelector('input[name="__RequestVerificationToken"]');
        if (token) headers.RequestVerificationToken = token.value;
    }

    const response = await fetch(url, { method, headers, body: JSON.stringify(data) });
    if (!response.ok) {
        const message = await response.text() || `Error ${response.status}: ${response.statusText}`;
        if (showError) error(message);
        throw new Error(message);
    }

    if (successMessage) success(successMessage);
    return response.headers.get('content-type')?.includes('application/json') ? response.json() : null;
}
