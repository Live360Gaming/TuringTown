/**
 * The @mention list over a phone's chat box: type "@" and the start of an alias, and pick the player. The server reads
 * the mention from the text. It lives in the chat box's wrapper, so it moves with the box. `chat` is a PhoneChat; pass
 * its keys through `onKey` first.
 */
export class MentionPicker {
    constructor(session, chat) {
        this.session = session;
        this.chat = chat;
        // {start, end, matches, index} while the list is open.
        this.open = null;

        const input = chat.input;
        this.input = input;
        input.setAttribute('role', 'combobox');
        input.setAttribute('aria-autocomplete', 'list');
        input.setAttribute('aria-expanded', 'false');

        this.list = document.createElement('ul');
        this.list.className = 'tt-mention-list';
        this.list.id = 'tt-mention-list';
        this.list.setAttribute('role', 'listbox');
        this.list.hidden = true;
        input.setAttribute('aria-controls', this.list.id);
        input.before(this.list);

        input.addEventListener('input', () => this.update());
        // Moving the cursor into or out of an "@name" opens or closes the list.
        input.addEventListener('click', () => this.update());
        input.addEventListener('keyup', e => {
            if (['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(e.key)) this.update();
        });
        input.addEventListener('blur', () => this.close());
    }

    setMaxHeight(px) {
        this.list.style.maxHeight = `${px}px`;
    }

    /** Keys for the open list; true when one was used here (so Enter picks a name rather than sending). */
    onKey(e) {
        const open = this.open;
        if (!open) return false;
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            const step = e.key === 'ArrowDown' ? 1 : -1;
            this.highlight((open.index + step + open.matches.length) % open.matches.length);
        } else if (e.key === 'Enter' || e.key === 'Tab') this.pick(open.matches[open.index]);
        else if (e.key === 'Escape') this.close();
        else return false;
        e.preventDefault();
        return true;
    }

    /**
     * Opens the list while the cursor is right after an "@" plus the start of a name, for example "hi @pur|". The "@"
     * must start the text or follow a space, so an email address does not open it. Aliases contain a space ("Purple
     * Mango"), so the typed part may too. It only stays open while some name still matches.
     */
    update() {
        const input = this.input;
        const caret = input.selectionStart ?? input.value.length;
        if (input.selectionEnd !== caret) return this.close();

        const before = input.value.slice(0, caret);
        const at = before.lastIndexOf('@');
        if (at < 0 || (at > 0 && !/\s/.test(before[at - 1]))) return this.close();

        const query = before.slice(at + 1).toLowerCase();
        const matches = this.session.roster.filter(p => p.id !== this.session.you?.id).filter(p => {
            const alias = p.alias.toLowerCase();
            // "pur", "mango" and "purple m" all find "Purple Mango".
            return alias.startsWith(query) || alias.split(/\s+/).some(word => word.startsWith(query));
        });
        if (matches.length === 0) return this.close();

        // Keep the highlighted name when it still matches, so typing does not make the choice jump around.
        const keepId = this.open?.matches[this.open.index]?.id;
        this.open = {start: at, end: caret, matches, index: Math.max(0, matches.findIndex(p => p.id === keepId))};
        this.render();
    }

    render() {
        const {matches, index} = this.open;
        this.list.replaceChildren(...matches.map((player, i) => {
            const item = document.createElement('li');
            item.className = 'tt-mention';
            item.id = `tt-mention-${i}`;
            item.setAttribute('role', 'option');
            item.style.setProperty('--tt-mention-color', player.color);
            // textContent only: the alias comes from the server.
            const dot = document.createElement('span');
            dot.className = 'tt-mention-dot';
            const name = document.createElement('span');
            name.textContent = player.alias;
            item.append(dot, name);
            // pointerdown + preventDefault keeps focus in the box, so the phone keyboard stays up.
            item.addEventListener('pointerdown', e => {
                e.preventDefault();
                this.pick(player);
            });
            item.addEventListener('pointerenter', () => this.highlight(i));
            return item;
        }));
        this.list.hidden = false;
        this.input.setAttribute('aria-expanded', 'true');
        this.highlight(index);
    }

    highlight(index) {
        this.open.index = index;
        [...this.list.children].forEach((item, i) => item.setAttribute('aria-selected', String(i === index)));
        this.list.children[index]?.scrollIntoView?.({block: 'nearest'});
        this.input.setAttribute('aria-activedescendant', `tt-mention-${index}`);
    }

    close() {
        this.open = null;
        this.list.hidden = true;
        this.list.replaceChildren();
        this.input.setAttribute('aria-expanded', 'false');
        this.input.removeAttribute('aria-activedescendant');
    }

    /** Swaps the typed "@pur" for "@Purple Mango ". */
    pick(player) {
        const {start, end} = this.open;
        this.input.setRangeText(`@${player.alias} `, start, end, 'end');
        this.input.focus();
        this.close();
        this.chat.reportTyping();
    }
}
