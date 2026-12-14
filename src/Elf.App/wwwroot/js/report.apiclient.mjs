import { apiRequest } from './apiClient.base.mjs';

export function getRequests(take = 10, offset = 0, linkId = null) {
    const params = { take, offset };
    if (linkId != null) params.linkId = linkId;
    return apiRequest('api/report/requests', { params });
}

export function getMostRequestedLinks(data) {
    return apiRequest('api/report/requests/link', { method: 'POST', data });
}

export function getClientTypeCounts(data, linkId = null) {
    return apiRequest('api/report/requests/clienttype', { method: 'POST', data, params: linkId == null ? {} : { linkId } });
}

export function getTrackingCounts(data, linkId = null) {
    return apiRequest('api/report/tracking', { method: 'POST', data, params: linkId == null ? {} : { linkId } });
}
