/**
 * "Paused" over a whole phone screen while the TV holds the game. A DOM element, like the link banner, so it also covers
 * the text boxes, which are drawn over the canvas.
 */
let element = null;

export function showPauseCover() {
    if (element) return;
    element = document.createElement('div');
    element.className = 'tt-pause-cover';
    element.setAttribute('role', 'status');
    const title = document.createElement('strong');
    title.textContent = 'Paused';
    const text = document.createElement('span');
    text.textContent = 'The game goes on when the TV resumes it.';
    element.append(title, text);
    document.body.append(element);
}

export function hidePauseCover() {
    element?.remove();
    element = null;
}
