import {ChatFeed} from './ChatFeed.js';
import {createTextButton} from './Button.js';
import {drawPlate} from './Plate.js';
import {COLORS} from '../theme.js';
import {hubErrorMessage} from '../gameHub.js';
import {buzz} from '../haptics.js';

// The least a phone's chat log shrinks to: the newest line and a bit of the one before.
const MIN_FEED = 76;

/**
 * The screen's own content (`main`, which scrolls when it does not fit) and the chat log (`feed`): side by side on a
 * wide short screen, else the content on top. `need` is the height the content wants (answers to read and tap): it gets
 * that first and the log takes what is left, never less than MIN_FEED. Without it they share the height.
 */
export function splitForChat(m, content, need = null) {
    const gap = m.space.md;
    if (m.columns === 2) {
        const mainW = Math.round(content.w * 0.56);
        return {
            main: {...content, w: mainW, cx: content.x + mainW / 2},
            feed: {x: content.x + mainW + gap * 1.5, y: content.y, w: content.w - mainW - gap * 1.5, h: content.h},
        };
    }
    const half = Math.max(110, Math.round(content.h * 0.5));
    const feedH = need === null ? half : Math.min(half, Math.max(MIN_FEED, content.h - need - gap));
    const mainH = Math.max(0, content.h - feedH - gap);
    return {
        main: {...content, h: mainH},
        feed: {x: content.x, y: content.y + mainH + gap, w: content.w, h: feedH},
    };
}

/**
 * The room's chat on a phone, in any game: the log, a text box and Send. Everyone shows by alias only, bots included,
 * and every line from someone else buzzes the same, so nothing hints at who is a bot. Make it in `build()` and place it
 * from `layout(m)` with `layout(m, feedBox, footer)`, where `footer` comes from `frame(m, {extra: chat.rowHeight(m)})`.
 *
 * Options: `send(text)` posts a line (the game's api); `onStatus(text, color)` shows a refusal ("Slow down a little.")
 * where the screen shows its messages; `shows(message)` picks which lines belong here (all by default); `canWrite` false shows the log only; `onMessage(message)` sees each new line;
 * `onKeyDown(e)` sees a key first and returns true when it handled it; `beforeSend()` and `onSent()` run around a send;
 * `placeholder(inputWidth)` picks the box's hint; `buzzMs` and `avatarPx` tune the feel.
 */
export class PhoneChat {
    constructor(stage, {
        send, onStatus = () => {}, canWrite = true, onMessage = () => {}, onKeyDown = () => false, beforeSend = () => {},
        onSent = () => {}, placeholder = () => 'Say something...', buzzMs = 40, avatarPx = 30,
        shows = () => true,
    }) {
        this.stage = stage;
        this.session = stage.session;
        this.options = {send, onStatus, onSent, beforeSend, placeholder, avatarPx};
        this.canWrite = canWrite;
        this.sending = false;
        this.typingReported = false;
        this.typingSentAt = 0;

        // A faint plate behind the log, so it reads as one box.
        this.plate = stage.add.graphics();
        // Lines that @mention you are shown in gold.
        this.feed = new ChatFeed(stage, {highlightPlayerId: this.session.you?.id ?? null});
        this.feed.setMessages(this.session.transcript.filter(shows));
        // After a reconnect the whole chat comes again, including anything said while this phone was away.
        stage.listen(this.session, 'transcript', transcript => this.feed.setMessages(transcript.filter(shows)));
        stage.listen(this.session, 'chat', message => {
            if (!shows(message)) return;
            this.feed.add(message);
            if (message.playerId !== this.session.you?.id) buzz(buzzMs);
            onMessage(message);
        });
        // "Purple Mango is typing..." for everyone else, bots included.
        const showTyping = typing => this.feed.setTyping(
            this.session.roster.filter(p => typing.has(p.id) && p.id !== this.session.you?.id).map(p => p.alias));
        stage.listen(this.session, 'typing', showTyping);
        showTyping(new Set(this.session.typing.keys()));
        stage.events.once('shutdown', () => {
            this.feed.destroy();
            if (this.typingReported) this.session.reportTyping(false);
        });

        if (!canWrite) return;
        // A real HTML input, so phones bring up their keyboard. Its wrapper can hold more (a game's @mention popup), so
        // that moves with the box.
        this.box = stage.add.dom(0, 0, 'div');
        this.box.node.className = 'tt-chatbox';
        const input = document.createElement('input');
        input.placeholder = placeholder(Infinity);
        input.className = 'tt-input';
        input.maxLength = 200;
        input.autocomplete = 'off';
        input.setAttribute('aria-label', 'Chat message');
        input.addEventListener('keydown', e => {
            if (onKeyDown(e)) return;
            if (e.key === 'Enter') this.send();
        });
        input.addEventListener('input', () => this.reportTyping());
        this.box.node.append(input);
        this.input = input;
        this.sendBtn = createTextButton(stage, 0, 0, 'Send', () => this.send(), {width: 110, height: 56, fontSize: '26px'});
    }

    /** The height of the text box row, for `frame(m, {extra})` (none when this phone can only read). */
    rowHeight(m) {
        return this.canWrite ? m.button.height : 0;
    }

    /** Tells the room while there is text in the box; repeated every few seconds so a stuck flag expires. */
    reportTyping(forceStop = false) {
        if (!this.input) return;
        const typing = !forceStop && this.input.value.trim().length > 0;
        const now = Date.now();
        if (typing && this.typingReported && now - this.typingSentAt < 4000) return;
        if (!typing && !this.typingReported) return;
        this.typingReported = typing;
        this.typingSentAt = now;
        this.session.reportTyping(typing);
    }

    async send() {
        const text = this.input?.value.trim();
        if (!text || this.sending) return;
        this.options.beforeSend();
        this.sending = true;
        const stage = this.stage;
        const visit = stage.visit;
        try {
            await this.options.send(text);
            if (!stage.isCurrent(visit)) return;
            this.input.value = '';
            this.reportTyping(true);
            this.options.onSent();
        } catch (err) {
            if (stage.isCurrent(visit)) this.options.onStatus(hubErrorMessage(err), COLORS.danger);
        } finally {
            // A new visit builds a new chat, so only this visit's flag is cleared.
            if (stage.visit === visit) this.sending = false;
        }
    }

    /** The log in `feed` ({x, y, w, h}) and the text box with Send across the top of `footer`. */
    layout(m, feed, footer) {
        drawPlate(this.plate.clear(), feed.x - 6, feed.y - 6, feed.w + 12, feed.h + 12, {alpha: 0.35, edgeAlpha: 0.25, radius: 12});
        this.feed.resize({
            x: feed.x + 4, y: feed.y + 2, width: feed.w - 14, height: Math.max(40, feed.h - 4),
            fontSize: Math.max(15, m.type.body - 1), avatarSize: Math.round(this.options.avatarPx * m.u),
        });

        if (!this.box?.active) return;
        const rowH = this.rowHeight(m);
        const gap = m.space.md;
        const sendW = Math.max(96, Math.round(104 * m.u));
        const inputW = footer.w - sendW - gap;
        const rowCenter = footer.y + rowH / 2;
        this.box.node.style.width = `${inputW}px`;
        this.input.style.height = `${rowH}px`;
        this.input.style.fontSize = `${Math.max(16, m.type.body)}px`;
        this.input.placeholder = this.options.placeholder(inputW);
        this.box.updateSize();
        // Placed by its top-left corner: Phaser's cached size (used to centre an element) can lag behind the CSS.
        this.box.setOrigin(0, 0).setPosition(footer.x, rowCenter - rowH / 2);
        this.sendBtn.resize(sendW, rowH, m.type.button).setPosition(footer.x + footer.w - sendW / 2, rowCenter);
    }
}
