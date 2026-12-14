import { escapeHtml } from './index.utils.mjs';
import { setLinkEnabled } from './links.apiclient.mjs';
import { elements } from './index.dom.mjs';
import { success as showSuccessToast, error as showErrorToast } from './toastService.mjs';

export function displayLinks(links, onSelect) {
    elements.linksData.innerHTML = '';

    links.forEach(link => {
        const linkRow = createLinkRow(link, onSelect);
        elements.linksData.appendChild(linkRow);
    });
}

function createLinkRow(link, onSelect) {
    const row = document.createElement('tr');
    row.className = 'fluent-table-row link-table-row';
    row.setAttribute('data-link-id', link.id);
    row.tabIndex = 0;
    row.setAttribute('aria-selected', 'false');

    const statusToggle = `
        <fluent-switch class="status-toggle" id="status-${link.id}" ${link.isEnabled ? 'checked' : ''} data-link-id="${link.id}" title="${link.isEnabled ? 'Enabled' : 'Disabled'}" aria-label="Toggle link status"></fluent-switch>
    `;

    const updateDate = new Date(link.updateTimeUtc).toLocaleDateString('en-US', {
        month: '2-digit',
        day: '2-digit',
        year: 'numeric'
    });

    // Create tags badges
    const tagsBadges = link.tags && link.tags.length > 0
        ? link.tags.map(tag => `<fluent-badge appearance="filled">${escapeHtml(tag.name)}</fluent-badge>`).join('')
        : '<span class="muted-text">(no tags)</span>';

    row.innerHTML = `
                    <td class="token-cell">
                        <a href="${getForwarderUrl(link.fwToken)}" target="_blank" class="code-link-token">
                            <code>
                                ${escapeHtml(link.fwToken)}
                            </code>
                        </a>
                    </td>
                    <td class="aka-cell">
                        ${link.akaName 
                            ? `<a href="${getAkaForwarderUrl(link.akaName)}" target="_blank">
                                    <code>${escapeHtml(link.akaName)}</code>
                               </a>` 
                            : `<span class="muted-text">(none)</span>`
                        }
                    </td>
                    <td class="url-cell">
                        <a class="fluent-table-text-cell" href="${escapeHtml(link.originUrl)}" target="_blank" title="${escapeHtml(link.originUrl)}">
                            ${escapeHtml(link.originUrl)}
                        </a>
                    </td>
                    <td class="note-cell">
                        <span class="fluent-table-text-cell" title="${escapeHtml(link.note || 'No note')}">${escapeHtml(link.note || 'No note')}</span>
                    </td>
                    <td>
                        <div class="tag-list">
                        ${tagsBadges}
                        </div>
                    </td>
                    <td class="status-cell">${statusToggle}</td>
                    <td class="metric-cell">
                        <span class="ttl-container">
                            ${link.ttl}
                        </span>
                    </td>
                    <td class="metric-cell">
                        <div class="link-hits-container">
                            ${link.hits}
                        </div>
                    </td>
                    <td class="date-cell">
                        <span class="muted-text">${updateDate}</span>
                    </td>
            `;

    row.addEventListener('click', function (e) {
        if (isInteractiveTarget(e.target)) {
            return;
        }

        selectLink(row);
        onSelect(link);
    });

    row.addEventListener('keydown', function (e) {
        if (e.key !== 'Enter' && e.key !== ' ') {
            return;
        }

        if (isInteractiveTarget(e.target)) {
            return;
        }

        e.preventDefault();
        selectLink(row);
        onSelect(link);
    });

    row.addEventListener('change', async function (e) {
        if (e.target.classList.contains('status-toggle')) {
            const toggle = e.target;
            const linkId = parseInt(toggle.getAttribute('data-link-id'));
            const isEnabled = toggle.checked;
            
            // Disable the toggle while processing
            toggle.disabled = true;
            
            try {
                await setLinkEnabled(linkId, isEnabled);
                // Update the title attribute to reflect the new state
                toggle.title = isEnabled ? 'Enabled' : 'Disabled';
            } catch (error) {
                console.error('Failed to update link status:', error);
                // Revert the toggle state on failure
                toggle.checked = !isEnabled;
            } finally {
                toggle.disabled = false;
            }
        }
    });

    return row;
}

function isInteractiveTarget(target) {
    if (!(target instanceof Element)) {
        return false;
    }

    return Boolean(target.closest('a, button, input, textarea, select, fluent-switch, fluent-button, [role="button"], [role="link"], [role="switch"]'));
}

function selectLink(row) {
    const selectedRows = elements.linksData.querySelectorAll('.link-table-row.is-selected');
    for (const selectedRow of selectedRows) {
        selectedRow.classList.remove('is-selected');
        selectedRow.setAttribute('aria-selected', 'false');
    }

    row.classList.add('is-selected');
    row.setAttribute('aria-selected', 'true');
}

export function showQRCodeModal(fwToken) {
    const url = getForwarderUrl(fwToken);

    elements.qrCodeUrl.textContent = url;

    new QRious({
        element: elements.qrCodeCanvas,
        value: url,
        size: 256,
        foreground: '#000000',
        background: '#ffffff'
    });

    elements.qrCodeModal.show();
}

export async function copyLinkToClipboard(fwToken) {
    try {
        const url = getForwarderUrl(fwToken);
        await navigator.clipboard.writeText(url);
        showSuccessToast('Link copied to clipboard!');
    } catch (error) {
        console.error('Failed to copy to clipboard:', error);
        // Fallback for older browsers
        try {
            const textArea = document.createElement('textarea');
            textArea.value = getForwarderUrl(fwToken);
            document.body.appendChild(textArea);
            textArea.select();
            document.execCommand('copy');
            document.body.removeChild(textArea);
            showSuccessToast('Link copied to clipboard!');
        } catch (fallbackError) {
            console.error('Fallback copy failed:', fallbackError);
            showErrorToast('Failed to copy link to clipboard');
        }
    }
}

function getForwarderUrl(token) {
    return `${window.location.origin}/fw/${encodeURIComponent(token)}`;
}

function getAkaForwarderUrl(aka) {
    return `${window.location.origin}/aka/${encodeURIComponent(aka)}`;
}
