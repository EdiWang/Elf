import { deleteLink } from './links.apiclient.mjs';
import { elements } from './index.dom.mjs';

let linkToDelete;

export function setupDeleteEventListeners(reload) {
    elements.confirmDeleteBtn.addEventListener('click', async () => {
        if (!linkToDelete) return;

        try {
            await deleteLink(linkToDelete);
            elements.deleteModal.hide();
            linkToDelete = null;
            await reload();
        } catch (error) {
            console.error('Error deleting link:', error);
        }
    });
}

export function showDeleteModal(link) {
    linkToDelete = link.id;
    elements.deleteTokenPreview.textContent = link.fwToken;
    elements.deleteUrlPreview.textContent = link.originUrl;
    elements.deleteModal.show();
}
