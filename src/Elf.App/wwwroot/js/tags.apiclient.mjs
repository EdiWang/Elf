import { apiRequest } from './apiClient.base.mjs';

export function getTags() {
    return apiRequest('api/tag/list');
}

export function createTag(data) {
    return apiRequest('api/tag', { method: 'POST', data, successMessage: 'Tag created successfully' });
}

export function updateTag(id, data) {
    return apiRequest(`api/tag/${id}`, { method: 'PUT', data, successMessage: 'Tag updated successfully' });
}

export function deleteTag(id) {
    return apiRequest(`api/tag/${id}`, { method: 'DELETE', successMessage: 'Tag deleted successfully' });
}
