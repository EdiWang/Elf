import { apiRequest } from './apiClient.base.mjs';

const base = 'api/link';

export function createLink(data) {
    return apiRequest(`${base}/create`, { method: 'POST', data, successMessage: 'Link created successfully' });
}

export function editLink(id, data) {
    return apiRequest(`${base}/${id}`, { method: 'PUT', data, successMessage: 'Link updated successfully' });
}

export function setLinkEnabled(id, isEnabled) {
    return apiRequest(`${base}/${id}/enable`, {
        method: 'PUT',
        params: { isEnabled },
        successMessage: `Link ${isEnabled ? 'enabled' : 'disabled'} successfully`
    });
}

export function getLinks({ term, tagIds, take, offset }) {
    if (tagIds.length) {
        return apiRequest(`${base}/list/tags`, { method: 'POST', data: { tagIds, take, offset } });
    }
    return apiRequest(`${base}/list`, { params: { term, take, offset } });
}

export function getLink(id) {
    return apiRequest(`${base}/${id}`);
}

export function deleteLink(id) {
    return apiRequest(`${base}/${id}`, { method: 'DELETE', successMessage: 'Link deleted successfully' });
}
