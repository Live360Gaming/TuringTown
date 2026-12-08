/**
 * The "Reconnecting..." line across the top of the page, on the phone and the TV alike. A DOM element, not a Phaser
 * object, so it stays put while scenes change underneath it, in both the phone and the fixed TV layout.
 */
let element = null;

export function showLinkBanner(text) {
    if (typeof document === 'undefined') return;
    if (!element) {
        element = document.createElement('div');
        element.className = 'tt-link-banner';
        element.setAttribute('role', 'status');
        element.setAttribute('aria-live', 'polite');
        document.body.append(element);
    }
    element.textContent = text;
}

export function hideLinkBanner() {
    element?.remove();
    element = null;
}
