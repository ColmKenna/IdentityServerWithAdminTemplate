// Kept in step with the 768px media queries in admin.css and the mobile-breakpoint
// attributes on every <ck-responsive-table>. See the note in admin.css for the full set.
const MOBILE_BREAKPOINT = 768;

document.addEventListener('DOMContentLoaded', initializeAdminPage);

function initializeAdminPage() {
    const sidebar = initializeSidebar();

    initializeUserMenu();
    initializeTooltips(sidebar.burger);
    initializeScopeDeletionDialog();
    initializeDialogCloseButtons();
    initializeDialogFocusReturn();
    initializeCopyButtons();
    initializeEditorTabs();
}

function initializeSidebar() {
    const storageKey = 'admin_sidebar_collapsed';
    document.documentElement.classList.remove('sidebar-collapsed-preload');

    const burger = document.getElementById('burger');
    const sidebar = document.getElementById('sidebar');
    const sidebarClose = document.getElementById('sidebarClose');
    const sidebarBackdrop = document.getElementById('sidebarBackdrop');
    const header = document.querySelector('header.header');
    const main = document.querySelector('main.main');

    function isMobileViewport() {
        return window.innerWidth <= MOBILE_BREAKPOINT;
    }

    function setInert(element, value) {
        if (!element) {
            return;
        }

        element.inert = value;
        if (value) {
            element.setAttribute('inert', '');
        } else {
            element.removeAttribute('inert');
        }
    }

    // One path for every desktop collapse, mobile open/close, and resize
    // transition so CSS classes, aria-expanded, and inert stay in lockstep.
    function syncSidebarState() {
        if (isMobileViewport()) {
            const open = document.body.classList.contains('sidebar-open');
            burger?.setAttribute('aria-expanded', String(open));
            setInert(sidebar, !open);
            setInert(header, open);
            setInert(main, open);
            return;
        }

        document.body.classList.remove('sidebar-open');
        const expanded = !document.body.classList.contains('collapsed');
        burger?.setAttribute('aria-expanded', String(expanded));
        setInert(sidebar, false);
        setInert(header, false);
        setInert(main, false);
    }

    function setDesktopCollapsed(collapsed) {
        document.body.classList.toggle('collapsed', collapsed);
        document.documentElement.classList.remove('sidebar-collapsed-preload');

        try {
            localStorage.setItem(storageKey, String(collapsed));
        } catch {
        }

        syncSidebarState();
    }

    function setMobileOpen(open, {returnFocus = false} = {}) {
        document.body.classList.toggle('sidebar-open', open);
        syncSidebarState();

        if (open) {
            const focusTarget = sidebarClose
                || sidebar?.querySelector('a, button, [tabindex]:not([tabindex="-1"])')
                || sidebar;
            focusTarget?.focus();
        } else if (returnFocus) {
            burger?.focus();
        }
    }

    try {
        if (localStorage.getItem(storageKey) === 'true') {
            document.body.classList.add('collapsed');
        }
    } catch {
    }

    syncSidebarState();

    if (burger) {
        burger.addEventListener('click', () => {
            if (isMobileViewport()) {
                setMobileOpen(!document.body.classList.contains('sidebar-open'), {returnFocus: true});
            } else {
                setDesktopCollapsed(!document.body.classList.contains('collapsed'));
            }
        });
    }

    if (sidebarClose) {
        sidebarClose.addEventListener('click', () => {
            if (document.body.classList.contains('sidebar-open')) {
                setMobileOpen(false, {returnFocus: true});
            }
        });
    }

    if (sidebarBackdrop) {
        sidebarBackdrop.addEventListener('click', () => {
            if (document.body.classList.contains('sidebar-open')) {
                setMobileOpen(false, {returnFocus: true});
            }
        });
    }

    document.addEventListener('keydown', event => {
        if (event.key !== 'Escape' || !isMobileViewport() || !document.body.classList.contains('sidebar-open')) {
            return;
        }

        setMobileOpen(false, {returnFocus: true});
    });

    window.addEventListener('resize', syncSidebarState);

    return {burger};
}

function initializeUserMenu() {
    const userMenu = document.getElementById('userMenu');
    const userButton = document.getElementById('userBtn');

    if (!userMenu || !userButton) {
        return;
    }

    // One path for every open and close, so the class the CSS reads and the
    // aria-expanded the button reports can never drift apart.
    function setOpen(open) {
        userMenu.classList.toggle('open', open);
        userButton.setAttribute('aria-expanded', String(open));
    }

    userButton.addEventListener('click', () => {
        setOpen(!userMenu.classList.contains('open'));
    });

    document.addEventListener('click', event => {
        if (!userMenu.contains(event.target)) {
            setOpen(false);
        }
    });

    document.addEventListener('keydown', event => {
        if (event.key !== 'Escape' || !userMenu.classList.contains('open')) {
            return;
        }

        // Closing hides the menu, so focus inside it has to be moved somewhere
        // deliberate rather than being dropped back to the document.
        const closingFocusedMenu = userMenu.contains(document.activeElement);
        setOpen(false);

        if (closingFocusedMenu) {
            userButton.focus();
        }
    });
}

function initializeTooltips(burger) {
    const tooltipId = 'sidebar-tooltip';
    const hideDelayMs = 120;
    const tooltip = document.createElement('div');
    tooltip.id = tooltipId;
    tooltip.className = 'tip';
    tooltip.setAttribute('role', 'tooltip');
    document.body.appendChild(tooltip);

    let tooltipTarget = null;
    let hideTimer = null;

    function cancelHide() {
        if (hideTimer !== null) {
            window.clearTimeout(hideTimer);
            hideTimer = null;
        }
    }

    function setDescribedBy(element) {
        const current = element.getAttribute('aria-describedby');
        const ids = current ? current.split(/\s+/).filter(Boolean) : [];
        if (!ids.includes(tooltipId)) {
            ids.push(tooltipId);
            element.setAttribute('aria-describedby', ids.join(' '));
        }
    }

    function clearDescribedBy(element) {
        const current = element.getAttribute('aria-describedby');
        if (!current) {
            return;
        }

        const remaining = current.split(/\s+/).filter(id => id && id !== tooltipId);
        if (remaining.length > 0) {
            element.setAttribute('aria-describedby', remaining.join(' '));
        } else {
            element.removeAttribute('aria-describedby');
        }
    }

    function hideTooltip() {
        cancelHide();
        tooltip.classList.remove('show');
        if (tooltipTarget) {
            clearDescribedBy(tooltipTarget);
            tooltipTarget = null;
        }
    }

    function scheduleHide() {
        cancelHide();
        hideTimer = window.setTimeout(hideTooltip, hideDelayMs);
    }

    function showTooltip(target) {
        if (!document.body.classList.contains('collapsed') || window.innerWidth <= MOBILE_BREAKPOINT || !target.dataset.tip) {
            return;
        }

        cancelHide();
        if (tooltipTarget && tooltipTarget !== target) {
            clearDescribedBy(tooltipTarget);
        }

        tooltipTarget = target;
        tooltip.textContent = target.dataset.tip;
        setDescribedBy(target);

        const targetBounds = target.getBoundingClientRect();
        tooltip.style.top = `${targetBounds.top + targetBounds.height / 2 - tooltip.offsetHeight / 2}px`;
        tooltip.style.left = `${targetBounds.right + 8}px`;
        tooltip.classList.add('show');
    }

    document.querySelectorAll('[data-tip]').forEach(element => {
        element.addEventListener('mouseenter', () => showTooltip(element));
        element.addEventListener('mouseleave', scheduleHide);
        element.addEventListener('focus', () => showTooltip(element));
        element.addEventListener('blur', hideTooltip);
    });

    tooltip.addEventListener('mouseenter', cancelHide);
    tooltip.addEventListener('mouseleave', scheduleHide);

    document.addEventListener('keydown', event => {
        if (event.key === 'Escape' && tooltip.classList.contains('show')) {
            hideTooltip();
        }
    });

    if (burger) {
        burger.addEventListener('click', hideTooltip);
    }

    document.querySelector('.sidebar-scroll')?.addEventListener('scroll', hideTooltip);
    window.addEventListener('resize', () => {
        if (window.innerWidth <= MOBILE_BREAKPOINT) {
            hideTooltip();
        }
    });
}

function initializeScopeDeletionDialog() {
    document.querySelectorAll('[data-action="delete-scope"]').forEach(button => {
        button.addEventListener('click', () => {
            const dialog = document.getElementById('delete-scope-modal');
            if (!dialog) {
                return;
            }

            const scopeName = button.dataset.deleteName || '';
            const referenceCount = parseInt(button.dataset.referenceCount || '0', 10);
            const isReferenced = referenceCount > 0;

            dialog.querySelector('#delete-scope-modal-name-input').value = scopeName;
            dialog.querySelector('#delete-scope-modal-name-text').textContent = scopeName;
            dialog.querySelector('#delete-scope-modal-blocked-name-text').textContent = scopeName;
            dialog.querySelector('#delete-scope-modal-blocked-count').textContent = referenceCount;
            dialog.querySelector('#delete-scope-modal-message').hidden = isReferenced;
            dialog.querySelector('#delete-scope-modal-blocked-message').hidden = !isReferenced;
            dialog.querySelector('#delete-scope-modal-confirm').disabled = isReferenced;
            dialog.setAttribute('aria-describedby', isReferenced ? 'delete-scope-modal-blocked-message' : 'delete-scope-modal-message');

            dialog._modalTrigger = button;
            dialog.showModal();
        });
    });
}

function initializeDialogCloseButtons() {
    document.querySelectorAll('[data-action="close-modal"]').forEach(button => {
        button.addEventListener('click', () => button.closest('dialog').close());
    });
}

function initializeDialogFocusReturn() {
    document.querySelectorAll('dialog.modal').forEach(dialog => {
        dialog.addEventListener('close', () => {
            const trigger = dialog._modalTrigger;
            dialog._modalTrigger = null;
            if (trigger && trigger.isConnected && typeof trigger.focus === 'function') {
                trigger.focus();
            }
        });
    });
}

function initializeCopyButtons() {
    document.querySelectorAll('[data-copy-target]').forEach(button => {
        button.addEventListener('click', () => {
            const target = document.getElementById(button.dataset.copyTarget);
            if (!target) return;
            const textToCopy = target.value !== undefined ? target.value : (target.textContent || '');
            navigator.clipboard.writeText(textToCopy).then(() => {
                const origText = button.textContent;
                button.textContent = 'Copied!';
                setTimeout(() => {
                    button.textContent = origText;
                }, 2000);
            });
        });
    });
}

function copySecretToClipboard() {
    const input = document.getElementById('generated-secret-input');
    if (!input) return;

    input.select();
    navigator.clipboard.writeText(input.value).then(() => {
        const btn = document.getElementById('copy-secret-btn');
        if (btn) {
            const origText = btn.textContent;
            btn.textContent = '✓ Copied!';
            setTimeout(() => {
                btn.textContent = origText;
            }, 2000);
        }
    });
}

function initializeEditorTabs() {
    const tabElements = document.querySelectorAll('.client-editor-tabs, .api-resource-editor-tabs, .user-details-tabs');

    if (tabElements.length === 0 || !window.customElements) {
        return;
    }

    window.customElements.whenDefined('ck-tabs').then(() => {
        tabElements.forEach(tabElement => {
            const shadowRoot = tabElement.shadowRoot;
            if (!shadowRoot) {
                return;
            }

            if (!shadowRoot.querySelector('[data-panel-height-fix]')) {
                const style = document.createElement('style');
                style.dataset.panelHeightFix = '';
                style.textContent = '.panel[style*="display: none"] { display: block !important; position: absolute !important; visibility: hidden !important; pointer-events: none !important; }';
                shadowRoot.appendChild(style);
            }

            equalizeTabHeights(tabElement);
        });

        let resizeTimeout;
        window.addEventListener('resize', () => {
            clearTimeout(resizeTimeout);
            resizeTimeout = setTimeout(() => tabElements.forEach(equalizeTabHeights), 150);
        });
    });
}

function equalizeTabHeights(tabElement) {
    const panels = tabElement.shadowRoot?.querySelectorAll('.panel');
    if (!panels || panels.length < 2) {
        return;
    }

    panels.forEach(panel => panel.style.removeProperty('min-height'));

    const panelHeights = Array.from(panels, panel => {
        const originalStyle = panel.getAttribute('style');
        const isHidden = getComputedStyle(panel).display === 'none';

        if (isHidden) {
            panel.style.setProperty('display', 'block', 'important');
            panel.style.setProperty('position', 'absolute', 'important');
            panel.style.setProperty('visibility', 'hidden', 'important');
            panel.style.setProperty('pointer-events', 'none', 'important');
        }

        const height = panel.scrollHeight;

        if (isHidden) {
            if (originalStyle === null) {
                panel.removeAttribute('style');
            } else {
                panel.setAttribute('style', originalStyle);
            }
        }

        return height;
    });

    const maximumHeight = Math.max(...panelHeights);
    panels.forEach(panel => panel.style.setProperty('min-height', `${maximumHeight}px`, 'important'));
}
