import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {createTextButton} from '../../../../core/ui/Button.js';
import {MIN_TOUCH} from '../../../../core/stage/playerMetrics.js';
import {PhoneChat} from '../../../../core/ui/PhoneChat.js';
import {createPlatedText} from '../../../../core/ui/Plate.js';
import {COLORS, HEX} from '../../../../core/theme.js';
import {chatHint, hotSeatCard, roundTitle} from '../../rounds.js';
import {buzz, hapticsEnabled, hapticsSupported, setHapticsEnabled} from '../../../../core/haptics.js';
import {sendChat} from '../../api.js';

// The anonymous chat on a phone. Only your alias is ever shown. Someone who has been voted out can read but not write.
export class TuringTownPlayerDiscussion extends PlayerStage {
    constructor() {
        super('TuringTownPlayerDiscussion', {escapeLeaves: false});
    }

    build() {
        // The hot seat chat and the final chat follow each other on this same screen, so a new round redraws it.
        const round = this.session.state.round;
        this.listen(this.session, 'state', state => {
            if (state.stage === 'Discussion' && state.round !== round) this.scene.restart();
        });
        this.canWrite = !this.session.spectating;

        this.title = this.addText(roundTitle(this.session.state), {fontStyle: '800'}).setOrigin(0, 0.5);

        // Each phone can turn its own buzz off. Hidden where the browser cannot vibrate at all (iPhones).
        this.buzzBtn = null;
        if (hapticsSupported()) {
            const label = () => `Buzz: ${hapticsEnabled() ? 'On' : 'Off'}`;
            this.buzzBtn = createTextButton(this, 0, 0, label(), () => {
                const on = setHapticsEnabled(!hapticsEnabled());
                this.buzzBtn.setLabel(label());
                if (on) buzz(40);
            }, {width: 110, height: 44, fontSize: '18px', variant: 'ghost'});
        }

        // The round's instruction sits here until something more urgent (a mention, an error) needs the line.
        const data = this.session.state.data;
        this.hint = data?.hotSeat?.id === this.session.you?.id ? 'You are on the hot seat!' : chatHint(data);
        this.statusText = this.addText(this.canWrite ? this.hint : 'You were voted out. You can only watch now.', {align: 'center'});
        // The hot seat's question and the answer under their name, on a card of its own.
        const card = hotSeatCard(data);
        this.card = createPlatedText(this, card, {style: {fontStyle: '700'}, look: {edge: HEX.gold, edgeAlpha: 0.7, alpha: 0.6}});
        this.card.setVisible(!!card);

        // The chat itself (core/ui/PhoneChat.js); this screen adds the @mention picker and the "mentioned you" note.
        this.mention = null;
        this.mentionList = null;
        this.chat = new PhoneChat(this, {
            send: text => sendChat(this.session, text),
            canWrite: this.canWrite,
            buzzMs: 60,
            avatarPx: 34,
            onStatus: (text, color) => this.setStatus(text, color),
            onMessage: message => this.notifyIfMentioned(message),
            onKeyDown: e => this.onMentionKey(e),
            beforeSend: () => this.closeMentions(),
            onSent: () => this.setStatus(this.hint),
            // A narrow box keeps the short hint, so it is never cut off mid-word.
            placeholder: width => width < 280 ? 'Say something…' : 'Say something... (@ to mention)',
        });
        if (this.canWrite) this.attachMentions(this.chat.input);
    }

    /** The @mention popup, in the chat box's wrapper so it moves with the box. */
    attachMentions(input) {
        this.inputEl = input;
        input.removeAttribute('aria-label');
        input.setAttribute('role', 'combobox');
        input.setAttribute('aria-autocomplete', 'list');
        input.setAttribute('aria-expanded', 'false');

        this.mentionList = document.createElement('ul');
        this.mentionList.className = 'tt-mention-list';
        this.mentionList.id = 'tt-mention-list';
        this.mentionList.setAttribute('role', 'listbox');
        this.mentionList.hidden = true;
        input.setAttribute('aria-controls', this.mentionList.id);
        input.before(this.mentionList);

        input.addEventListener('input', () => this.updateMentions());
        // Moving the cursor into or out of an "@name" opens or closes the popup.
        input.addEventListener('click', () => this.updateMentions());
        input.addEventListener('keyup', e => {
            if (e.key === 'ArrowLeft' || e.key === 'ArrowRight' || e.key === 'Home' || e.key === 'End') this.updateMentions();
        });
        input.addEventListener('blur', () => this.closeMentions());
    }

    /** Keys for the open popup; true when one was used here (so Enter picks a name rather than sending). */
    onMentionKey(e) {
        const m = this.mention;
        if (!m) return false;
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            const step = e.key === 'ArrowDown' ? 1 : -1;
            this.highlightMention((m.index + step + m.matches.length) % m.matches.length);
            return true;
        }
        if (e.key === 'Enter' || e.key === 'Tab') {
            e.preventDefault();
            this.pickMention(m.matches[m.index]);
            return true;
        }
        if (e.key === 'Escape') {
            e.preventDefault();
            this.closeMentions();
            return true;
        }
        return false;
    }

    /**
     * Opens the popup while the cursor is right after an "@" plus the start of a name, for example "hi @pur|".
     * The "@" must start the text or follow a space, so an email address does not open it. Aliases contain a
     * space ("Purple Mango"), so the typed part may too. It only stays open while some name still matches.
     */
    updateMentions() {
        const input = this.inputEl;
        const caret = input.selectionStart ?? input.value.length;
        if (input.selectionEnd !== caret) return this.closeMentions();

        const before = input.value.slice(0, caret);
        const at = before.lastIndexOf('@');
        if (at < 0 || (at > 0 && !/\s/.test(before[at - 1]))) return this.closeMentions();

        const query = before.slice(at + 1).toLowerCase();
        const youId = this.session.you?.id;
        const matches = this.session.roster
            .filter(p => p.alive && p.id !== youId)
            .filter(p => {
                const alias = p.alias.toLowerCase();
                // "pur", "mango" and "purple m" all find "Purple Mango".
                return alias.startsWith(query) || alias.split(/\s+/).some(word => word.startsWith(query));
            });
        if (matches.length === 0) return this.closeMentions();

        // Keep the highlighted name when it still matches, so typing does not make the choice jump around.
        const keepId = this.mention?.matches[this.mention.index]?.id;
        const index = Math.max(0, matches.findIndex(p => p.id === keepId));
        this.mention = {start: at, end: caret, matches, index};
        this.renderMentions();
    }

    renderMentions() {
        const {matches, index} = this.mention;
        const list = this.mentionList;
        list.replaceChildren(...matches.map((player, i) => {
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
                this.pickMention(player);
            });
            item.addEventListener('pointerenter', () => this.highlightMention(i));
            return item;
        }));
        list.hidden = false;
        this.inputEl.setAttribute('aria-expanded', 'true');
        this.highlightMention(index);
    }

    highlightMention(index) {
        this.mention.index = index;
        [...this.mentionList.children].forEach((item, i) => item.setAttribute('aria-selected', String(i === index)));
        this.mentionList.children[index]?.scrollIntoView?.({block: 'nearest'});
        this.inputEl.setAttribute('aria-activedescendant', `tt-mention-${index}`);
    }

    closeMentions() {
        this.mention = null;
        if (!this.mentionList) return;
        this.mentionList.hidden = true;
        this.mentionList.replaceChildren();
        this.inputEl.setAttribute('aria-expanded', 'false');
        this.inputEl.removeAttribute('aria-activedescendant');
    }

    /** Swaps the typed "@pur" for "@Purple Mango ". */
    pickMention(player) {
        const {start, end} = this.mention;
        const input = this.inputEl;
        input.setRangeText(`@${player.alias} `, start, end, 'end');
        input.focus();
        this.closeMentions();
        this.chat.reportTyping();
    }

    /** Someone @mentioned you: say so, and buzz the phone if it can. */
    notifyIfMentioned(message) {
        const me = this.session.you;
        if (!me || message.playerId === me.id || !message.mentions?.includes(me.id)) return;

        buzz([120, 60, 120]);
        this.setStatus(`${message.alias} mentioned you`, '#ffd54a');
        this.time.delayedCall(4000, () => this.setStatus(this.hint));
    }

    /** A new status line can be taller or shorter, so the screen is laid out again. */
    setStatus(text, color = COLORS.text) {
        this.statusText.setText(text).setColor(color);
        this.relayout();
    }

    layout(m) {
        const rowH = this.chat.rowHeight(m);
        const {content, footer} = this.frame(m, {extra: rowH});
        const gap = m.space.md;
        // On a short, wide screen the round's info sits on the left and the chat on the right.
        const twoCol = m.columns === 2;
        const infoW = twoCol ? Math.round(content.w * 0.42) : content.w;

        // Title row: the round's name, with the buzz switch on the right.
        const buzzW = Math.max(96, Math.round(104 * m.u));
        const rowY = content.y + 22 * m.u;
        this.buzzBtn?.resize(buzzW, MIN_TOUCH, m.type.small)
            .setPosition(content.x + infoW - buzzW / 2, rowY);
        const titleRoom = infoW - (this.buzzBtn ? buzzW + gap : 0);
        this.title.setPosition(content.x, rowY);
        this.fitText(this.title, m.type.title, titleRoom, 18);
        const infoTop = rowY + 22 * m.u + gap;

        // The hint and the hot seat card scroll if they need more room than they get.
        this.fitBlock(this.statusText, m.type.body, infoW);
        this.card.relayout(infoW, m.type.body);
        const natural = (this.statusText.text ? this.statusText.height + m.space.md : 0) + (this.card.visible ? this.card.layoutHeight : 0);
        const infoH = twoCol ? content.y + content.h - infoTop : Math.min(natural, Math.round(content.h * 0.42));
        this.stack([this.statusText, this.card], {x: content.x, y: infoTop, w: infoW, h: Math.max(0, infoH)}, {align: 'top', gap: m.space.md});

        const feed = twoCol
            ? {x: content.x + infoW + gap * 1.5, y: content.y, w: content.w - infoW - gap * 1.5, h: content.h}
            : {x: content.x, y: infoTop + infoH + (infoH > 0 ? gap : 0), w: content.w, h: 0};
        if (!twoCol) feed.h = content.y + content.h - feed.y;
        // The popup can grow up to the top of the chat, then scrolls. Set before the box is measured.
        if (this.mentionList) this.mentionList.style.maxHeight = `${Math.max(120, footer.y - rowH / 2 - content.y)}px`;
        this.chat.layout(m, feed, footer);
    }
}
