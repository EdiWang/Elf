export function createPaginationItems(totalPages, currentPage) {
    if (totalPages <= 1) {
        return [];
    }

    const items = [
        createPageButton('Previous', 'prev', currentPage === 0)
    ];

    const startPage = Math.max(0, currentPage - 2);
    const endPage = Math.min(totalPages - 1, currentPage + 2);

    if (startPage > 0) {
        items.push(createPageButton('1', '0'));

        if (startPage > 1) {
            items.push(createEllipsis('start'));
        }
    }

    for (let i = startPage; i <= endPage; i++) {
        items.push(createPageButton(String(i + 1), String(i), false, i === currentPage));
    }

    if (endPage < totalPages - 1) {
        if (endPage < totalPages - 2) {
            items.push(createEllipsis('end'));
        }

        items.push(createPageButton(String(totalPages), String(totalPages - 1)));
    }

    items.push(createPageButton('Next', 'next', currentPage === totalPages - 1));

    return items;
}

function createPageButton(label, page, disabled = false, current = false) {
    return {
        key: `page-${page}`,
        type: 'button',
        label,
        page,
        disabled,
        current
    };
}

function createEllipsis(position) {
    return {
        key: `ellipsis-${position}`,
        type: 'ellipsis',
        label: '...'
    };
}
