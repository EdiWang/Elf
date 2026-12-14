import { Alpine } from './alpine-init.mjs';
import { getLinks } from './links.apiclient.mjs';
import { getTags } from './tags.apiclient.mjs';
import { displayLinks, showQRCodeModal, copyLinkToClipboard } from './index.links.mjs';
import { createPaginationItems } from './index.pagination.mjs';
import { setupDeleteEventListeners, showDeleteModal } from './index.delete.mjs';
import { setupLinkEditEventListeners, showLinkEditModal } from './index.linkEdit.mjs';
import { warning } from './toastService.mjs';

Alpine.data('linksDashboard', () => ({
    isLoading: false,
    loadFailed: false,
    requestId: 0,
    term: '',
    tagIds: [],
    selectedTagFilterNames: [],
    selectedLink: null,
    currentPage: 0,
    pageSize: 10,
    totalRows: 0,

    init() {
        const reload = () => this.load();
        setupDeleteEventListeners(reload);
        setupLinkEditEventListeners(reload);
        void this.initializeTagFilter();
        void this.load();
    },

    get recordsInfo() {
        const offset = this.currentPage * this.pageSize;
        const end = Math.min(offset + this.pageSize, this.totalRows);
        return `Showing ${offset + 1}-${end} of ${this.totalRows} records`;
    },

    get totalPages() {
        return Math.ceil(this.totalRows / this.pageSize);
    },

    get paginationItems() {
        return createPaginationItems(this.totalPages, this.currentPage);
    },

    async load(page = this.currentPage) {
        const id = ++this.requestId;
        this.isLoading = true;
        this.loadFailed = false;
        try {
            const { links, totalRows } = await getLinks({
                term: this.term, tagIds: this.tagIds, take: this.pageSize, offset: page * this.pageSize
            });
            if (id !== this.requestId) return;

            // Deleting the last row on a page can move the last page back.
            if (totalRows > 0 && page * this.pageSize >= totalRows) {
                return this.load(Math.ceil(totalRows / this.pageSize) - 1);
            }

            this.currentPage = totalRows ? page : 0;
            this.totalRows = totalRows;
            this.selectedLink = null;
            displayLinks(links, link => { this.selectedLink = link; });
        } catch (error) {
            if (id !== this.requestId) return;
            console.error('Error loading links:', error);
            this.loadFailed = true;
            this.selectedLink = null;
            displayLinks([]);
        } finally {
            if (id === this.requestId) this.isLoading = false;
        }
    },

    goToPage(page) {
        const target = page === 'prev' ? this.currentPage - 1
            : page === 'next' ? this.currentPage + 1 : Number(page);
        if (target >= 0 && target < this.totalPages && target !== this.currentPage) {
            return this.load(target);
        }
    },

    changePageSize(value) {
        const size = Number(value);
        if (!Number.isInteger(size) || size < 1) return;
        this.pageSize = size;
        return this.load(0);
    },

    async initializeTagFilter() {
        try {
            const tags = await getTags();
            const options = tags.sort((a, b) => a.name.localeCompare(b.name)).map(tag => {
                const option = document.createElement('fluent-option');
                option.setAttribute('value', tag.id);
                option.textContent = tag.name;
                return option;
            });
            this.$refs.tagFilterListbox.replaceChildren(...options);
        } catch (error) {
            console.error('Error loading tags:', error);
        }
    },

    get selectedTagFilterLabel() {
        return this.selectedTagFilterNames.join(', ') || 'Select tags to filter...';
    },

    syncTagNames() {
        this.selectedTagFilterNames = Array.from(this.$refs.tagFilter.selectedOptions, option => option.textContent.trim());
    },

    search() {
        this.term = this.$refs.searchTerm.value.trim();
        return this.clearTagFilter();
    },

    clearSearch() {
        this.$refs.searchTerm.value = '';
        return this.search();
    },

    searchByTags() {
        const ids = Array.from(this.$refs.tagFilter.selectedOptions, option => Number(option.value));
        if (!ids.length) {
            warning('Please select at least one tag to search.');
            return;
        }
        this.$refs.searchTerm.value = '';
        this.term = '';
        this.tagIds = ids;
        return this.load(0);
    },

    clearTagFilter() {
        const filter = this.$refs.tagFilter;
        for (const option of filter.querySelectorAll('fluent-option')) {
            option.selected = false;
            if ('currentSelected' in option) option.currentSelected = false;
            option.removeAttribute('selected');
        }
        filter.value = '';
        this.selectedTagFilterNames = [];
        this.tagIds = [];
        return this.load(0);
    },

    viewReport(id) {
        window.open(new URL(`Report?linkId=${id}`, document.baseURI).href, '_blank');
    },

    showQRCodeModal,
    copyLinkToClipboard,
    showLinkEditModal,
    showDeleteModal
}));
