import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {createTextButton} from '../../../../core/ui/Button.js';
import {MIN_TOUCH} from '../../../../core/stage/playerMetrics.js';
import {ChatFeed} from '../../../../core/ui/ChatFeed.js';
import {createPlatedText, drawPlate} from '../../../../core/ui/Plate.js';
import {COLORS, HEX} from '../../../../core/theme.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {chatHint, hotSeatCard, roundTitle} from '../../rounds.js';
import {buzz, hapticsEnabled, hapticsSupported, setHapticsEnabled} from '../../../../core/haptics.js';
import {sendChat} from '../../api.js';

// The anonymous chat on a phone. Only your alias is ever shown. Someone who has been voted out can read but not write.
export class TuringTownPlayerDiscussion extends PlayerStage {
    constructor() {
        super('TuringTownPlayerDiscussion', {escapeLeaves: false});
    }

    build() {
        this.sending = false;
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
        // A faint plate behind the chat, so the log reads as one box.
        this.feedPlate = this.add.graphics();

        // Lines that @mention you are shown in gold.
        this.feed = new ChatFeed(this, {highlightPlayerId: this.session.you?.id ?? null});
        this.feed.setMessages(this.session.transcript);
        // After a reconnect the whole chat comes again, including anything said while this phone was away.
        this.listen(this.session, 'transcript', transcript => this.feed.setMessages(transcript));
        this.listen(this.session, 'chat', message => {
            this.feed.add(message);
            // Everyone's buzz is identical for every message, so it never hints at who is a bot.
            if (message.playerId !== this.session.you?.id) buzz(60);
            this.notifyIfMentioned(message);
        });
        // "Purple Mango is typing..." for everyone else, bots included.
        const showTyping = typing => this.feed.setTyping(
            this.session.roster.filter(p => typing.has(p.id) && p.id !== this.session.you?.id).map(p => p.alias));
        this.listen(this.session, 'typing', showTyping);
        showTyping(new Set(this.session.typing.keys()));
        this.events.once('shutdown', () => {
            this.feed.destroy();
            if (this.typingReported) this.session.reportTyping(false);
        });

        if (this.canWrite) {
            // A real HTML input so phones bring up their keyboard. It sits in a wrapper that also holds the
            // @mention popup, so the popup moves with the box.
            this.chatInput = this.add.dom(0, 0, 'div');
            const box = this.chatInput.node;
            box.className = 'tt-chatbox';

            const input = document.createElement('input');
            input.placeholder = 'Say something... (@ to mention)';
            input.className = 'tt-input';
            input.maxLength = 200;
            input.autocomplete = 'off';
            input.setAttribute('role', 'combobox');
            input.setAttribute('aria-autocomplete', 'list');
            input.setAttribute('aria-expanded', 'false');
            this.inputEl = input;

            this.mentionList = document.createElement('ul');
            this.mentionList.className = 'tt-mention-list';
            this.mentionList.id = 'tt-mention-list';
            this.mentionList.setAttribute('role', 'listbox');
            this.mentionList.hidden = true;
            input.setAttribute('aria-controls', this.mentionList.id);
            box.append(this.mentionList, input);

            this.mention = null;
            input.addEventListener('keydown', e => this.onKeyDown(e));
            input.addEventListener('input', () => {
                this.reportTyping();
                this.updateMentions();
            });
            // Moving the cursor into or out of an "@name" opens or closes the popup.
            input.addEventListener('click', () => this.updateMentions());
            input.addEventListener('keyup', e => {
                if (e.key === 'ArrowLeft' || e.key === 'ArrowRight' || e.key === 'Home' || e.key === 'End') this.updateMentions();
            });
            input.addEventListener('blur', () => this.closeMentions());

            this.sendBtn = createTextButton(this, 0, 0, 'Send', () => this.send(), {width: 110, height: 56, fontSize: '26px'});
        }
    }

    onKeyDown(e) {
        const m = this.mention;
        if (m) {
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault();
                const step = e.key === 'ArrowDown' ? 1 : -1;
                this.highlightMention((m.index + step + m.matches.length) % m.matches.length);
                return;
            }
            if (e.key === 'Enter' || e.key === 'Tab') {
                e.preventDefault();
                this.pickMention(m.matches[m.index]);
                return;
            }
            if (e.key === 'Escape') {
                e.preventDefault();
                this.closeMentions();
                return;
            }
        }
        if (e.key === 'Enter') this.send();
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
        this.reportTyping();
    }

    /** Someone @mentioned you: say so, and buzz the phone if it can. */
    notifyIfMentioned(message) {
        const me = this.session.you;
        if (!me || message.playerId === me.id || !message.mentions?.includes(me.id)) return;

        buzz([120, 60, 120]);
        this.setStatus(`${message.alias} mentioned you`, '#ffd54a');
        this.time.delayedCall(4000, () => this.setStatus(this.hint));
    }

    /** Tells the room while there is text in the box. Repeats every few seconds, so a stuck flag is refreshed or expires. */
    reportTyping(forceStop = false) {
        const typing = !forceStop && this.inputEl.value.trim().length > 0;
        const now = Date.now();
        if (typing && this.typingReported && now - this.typingSentAt < 4000) return;
        if (!typing && !this.typingReported) return;
        this.typingReported = typing;
        this.typingSentAt = now;
        this.session.reportTyping(typing);
    }

    async send() {
        const input = this.inputEl;
        const text = input.value.trim();
        if (!text || this.sending) return;
        this.closeMentions();

        this.sending = true;
        const visit = this.visit;
        try {
            await sendChat(this.session, text);
            if (!this.isCurrent(visit)) return;
            input.value = '';
            this.reportTyping(true);
            this.setStatus(this.hint);
        } catch (err) {
            if (this.isCurrent(visit)) this.setStatus(hubErrorMessage(err), COLORS.danger);
        } finally {
            // A new visit starts with its own flag (reset in build), so only this visit's is cleared.
            if (this.visit === visit) this.sending = false;
        }
    }

    /** A new status line can be taller or shorter, so the screen is laid out again. */
    setStatus(text, color = COLORS.text) {
        this.statusText.setText(text).setColor(color);
        this.relayout();
    }

    layout(m) {
        const rowH = this.canWrite ? m.button.height : 0;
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
        drawPlate(this.feedPlate, feed.x - 6, feed.y - 6, feed.w + 12, feed.h + 12, {alpha: 0.35, edgeAlpha: 0.25, radius: 12});
        this.feed.resize({
            x: feed.x + 4, y: feed.y + 2, width: feed.w - 14, height: feed.h - 4,
            fontSize: Math.max(15, m.type.body - 1), avatarSize: Math.round(34 * m.u),
        });

        if (this.canWrite && this.chatInput.active) {
            const sendW = Math.max(96, Math.round(104 * m.u));
            const inputW = footer.w - sendW - gap;
            const rowCenter = footer.y + rowH / 2;
            this.chatInput.node.style.width = `${inputW}px`;
            this.inputEl.style.height = `${rowH}px`;
            this.inputEl.style.fontSize = `${Math.max(16, m.type.body)}px`;
            // A narrow box keeps the short hint, so it is never cut off mid-word.
            this.inputEl.placeholder = inputW < 280 ? 'Say something…' : 'Say something... (@ to mention)';
            // The popup can grow up to the top of the chat, then scrolls.
            this.mentionList.style.maxHeight = `${Math.max(120, rowCenter - content.y - rowH)}px`;
            this.chatInput.updateSize();
            this.chatInput.setOrigin(0, 0).setPosition(footer.x, rowCenter - rowH / 2);
            this.sendBtn.resize(sendW, rowH, m.type.button).setPosition(footer.x + footer.w - sendW / 2, rowCenter);
        }
    }
}
