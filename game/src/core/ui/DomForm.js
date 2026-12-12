// The HTML form a phone screen uses when it needs the keyboard (a game's questions, written answers or a typed number):
// real inputs, so phones bring up their keyboard and scroll to the field being typed in. The fields
// scroll and the submit button stays below them, so it never covers one. Styled by style.css (.tt-form and friends).

/**
 * Makes the form with its submit button (which calls `onSubmit`). Returns `root`, where the fields go, and `dom`, the
 * Phaser DOM element to lay out (see layoutFormScreen).
 */
export function createDomForm(scene, {submitLabel = 'Send', onSubmit} = {}) {
    // Phaser sets display: block on the element it holds, so the flex layout lives on an inner element.
    const dom = scene.add.dom(0, 0, 'div');
    const wrap = dom.node;
    wrap.className = 'tt-formwrap';
    const root = document.createElement('div');
    root.className = 'tt-form';
    wrap.append(root);
    // A focused field scrolls into view, so the keyboard does not hide it.
    root.addEventListener('focusin', e => e.target.scrollIntoView?.({block: 'nearest'}));

    const send = document.createElement('button');
    send.textContent = submitLabel;
    send.className = 'tt-submit';
    send.addEventListener('click', () => onSubmit?.());
    wrap.append(send);
    return {dom, root};
}

/**
 * One question in the form: a small `eyebrow` line over the question's `text`, both set as textContent only (the text
 * comes from the server). Returns the fieldset, already in the form, for the caller to add its input to.
 */
export function addFormQuestion(root, eyebrow, text) {
    const box = document.createElement('fieldset');
    box.className = 'tt-q';
    const legend = document.createElement('legend');
    const eyebrowEl = document.createElement('span');
    eyebrowEl.className = 'tt-eyebrow';
    eyebrowEl.textContent = eyebrow;
    const textEl = document.createElement('span');
    textEl.className = 'tt-q-text';
    textEl.textContent = text;
    legend.append(eyebrowEl, textEl);
    box.append(legend);
    root.append(box);
    return box;
}

/**
 * Lays out a form screen in `content` (a frame's content box): the `title` text on top, the `status` text (if it says
 * anything) at the bottom, and `form` (from createDomForm), which scrolls with its button pinned, filling the space between.
 */
export function layoutFormScreen(form, {title, status}, content, gap) {
    title.setPosition(content.cx, content.y + title.height / 2);
    const statusH = status.text ? status.height + gap : 0;
    status.setPosition(content.cx, content.y + content.h - status.height / 2);
    const formTop = content.y + title.height + gap;
    const formH = Math.max(120, content.y + content.h - statusH - formTop);
    // Placed by its top-left corner: Phaser's cached size (used to centre an element) can lag behind the CSS.
    form.setOrigin(0, 0).setPosition(content.x, formTop);
    form.node.style.width = `${content.w}px`;
    form.node.style.height = `${formH}px`;
    form.node.style.maxHeight = `${formH}px`;
    form.updateSize();
}
