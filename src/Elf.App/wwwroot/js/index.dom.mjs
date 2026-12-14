import { createDialogController } from './dialogService.mjs';

// DOM element references
export const elements = {
    linksData: document.getElementById('linksData'),
    addLinkBtn: document.getElementById('addLinkBtn'),
    qrCodeModal: createDialogController(document.getElementById('qrCodeModal')),
    qrCodeCanvas: document.getElementById('qrCodeCanvas'),
    qrCodeUrl: document.getElementById('qrCodeUrl'),
    deleteModal: createDialogController(document.getElementById('deleteModal')),
    deleteTokenPreview: document.getElementById('deleteTokenPreview'),
    deleteUrlPreview: document.getElementById('deleteUrlPreview'),
    confirmDeleteBtn: document.getElementById('confirmDeleteBtn'),

    // Link Edit Modal elements
    linkEditModal: createDialogController(document.getElementById('linkEditModal')),
    linkEditModalLabel: document.getElementById('linkEditModalLabel'),
    linkEditForm: document.getElementById('linkEditForm'),
    originUrl: document.getElementById('originUrl'),
    note: document.getElementById('note'),
    akaName: document.getElementById('akaName'),
    isEnabled: document.getElementById('isEnabled'),
    ttl: document.getElementById('ttl'),
    tags: document.getElementById('tags'),
    tagInput: document.getElementById('tagInput'),
    tagSuggestions: document.getElementById('tagSuggestions'),
    tagSuggestionsList: document.getElementById('tagSuggestionsList'),
    saveLinkBtn: document.getElementById('saveLinkBtn'),
    saveSpinner: document.getElementById('saveSpinner'),
    modalErrorAlert: document.getElementById('modalErrorAlert'),
    modalErrorMessage: document.getElementById('modalErrorMessage')
};