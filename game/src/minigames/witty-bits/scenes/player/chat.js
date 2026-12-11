import {ChatFeed} from '../../../../core/ui/ChatFeed.js';
import {createTextButton} from '../../../../core/ui/Button.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {COLORS} from '../../../../core/theme.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {buzz} from '../../../../core/haptics.js';
import {sendChat} from '../../api.js';

/**
 * The screen's own content (`main`, which scrolls when it does not fit) and the chat log (`feed`): side by side on a
 * wide short screen, else the content on top. `roomy`: the content needs most of the height (answers to vote on).
 */
export function splitForChat(m, content, roomy) {
    const gap = m.space.md;
    if (m.columns === 2) {
        const mainW = Math.round(content.w * 0.56);
        return {
            main: {...content, w: mainW, cx: content.x + mainW / 2},
            feed: {x: content.x + mainW + gap * 1.5, y: content.y, w: content.w - mainW - gap * 1.5, h: content.h},
        };
    }
    const feedH = Math.max(110, Math.round(content.h * (roomy ? 0.34 : 0.5)));
    const mainH = Math.max(0, content.h - feedH - gap);
    return {
        main: {...content, h: mainH},
        feed: {x: content.x, y: content.y + mainH + gap, w: content.w, h: feedH},
    };
}

/**
 * The room's chat on a Witty Bits phone screen: the log, a text box and Send. Everyone shows by alias only, bots
 * included, exactly like the Turing Town chat. Make it in `build()` and place it from `layout(m)` with
 * `layout(m, feedBox, footer)`, where `footer` comes from `frame(m, {extra: chat.rowHeight(m)})`.
 * `onStatus(text, color)` shows a refusal ("Slow down a little.") where the screen shows its messages.
 */
export class PhoneChat {
    constructor(stage, {onStatus = () => {}} = {}) {
        this.stage = stage;
        this.session = stage.session;
        this.onStatus = onStatus;
        this.sending = false;
        this.typingReported = false;
        this.typingSentAt = 0;

        // A faint plate behind the log, so it reads as one box.
        this.plate = stage.add.graphics();
        this.feed = new ChatFeed(stage, {highlightPlayerId: this.session.you?.id ?? null});
        this.feed.setMessages(this.session.transcript);
        stage.listen(this.session, 'transcript', transcript => this.feed.setMessages(transcript));
        stage.listen(this.session, 'chat', message => {
            this.feed.add(message);
            // The same short buzz for everyone's lines, so it never hints at who is a bot.
            if (message.playerId !== this.session.you?.id) buzz(40);
        });
        const showTyping = typing => this.feed.setTyping(
            this.session.roster.filter(p => typing.has(p.id) && p.id !== this.session.you?.id).map(p => p.alias));
        stage.listen(this.session, 'typing', showTyping);
        showTyping(new Set(this.session.typing.keys()));

        // A real HTML input, so phones bring up their keyboard.
        this.box = stage.add.dom(0, 0, 'div');
        this.box.node.className = 'tt-chatbox';
        const input = document.createElement('input');
        input.placeholder = 'Say something...';
        input.className = 'tt-input';
        input.maxLength = 200;
        input.autocomplete = 'off';
        input.setAttribute('aria-label', 'Chat message');
        input.addEventListener('keydown', e => {
            if (e.key === 'Enter') this.send();
        });
        input.addEventListener('input', () => this.reportTyping());
        this.box.node.append(input);
        this.input = input;
        this.sendBtn = createTextButton(stage, 0, 0, 'Send', () => this.send(), {width: 110, height: 56, fontSize: '26px'});

        stage.events.once('shutdown', () => {
            this.feed.destroy();
            if (this.typingReported) this.session.reportTyping(false);
        });
    }

    /** The height of the text box row, for `frame(m, {extra})`. */
    rowHeight(m) {
        return m.button.height;
    }

    /** Tells the room while there is text in the box; repeated every few seconds so a stuck flag expires. */
    reportTyping(forceStop = false) {
        const typing = !forceStop && this.input.value.trim().length > 0;
        const now = Date.now();
        if (typing && this.typingReported && now - this.typingSentAt < 4000) return;
        if (!typing && !this.typingReported) return;
        this.typingReported = typing;
        this.typingSentAt = now;
        this.session.reportTyping(typing);
    }

    async send() {
        const text = this.input.value.trim();
        if (!text || this.sending) return;
        this.sending = true;
        const stage = this.stage;
        const visit = stage.visit;
        try {
            await sendChat(this.session, text);
            if (!stage.isCurrent(visit)) return;
            this.input.value = '';
            this.reportTyping(true);
        } catch (err) {
            if (stage.isCurrent(visit)) this.onStatus(hubErrorMessage(err), COLORS.danger);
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
            fontSize: Math.max(15, m.type.body - 1), avatarSize: Math.round(30 * m.u),
        });

        if (!this.box.active) return;
        const rowH = this.rowHeight(m);
        const gap = m.space.md;
        const sendW = Math.max(96, Math.round(104 * m.u));
        const inputW = footer.w - sendW - gap;
        const rowCenter = footer.y + rowH / 2;
        this.box.node.style.width = `${inputW}px`;
        this.input.style.height = `${rowH}px`;
        this.input.style.fontSize = `${Math.max(16, m.type.body)}px`;
        this.box.updateSize();
        // Placed by its top-left corner: Phaser's cached size (used to centre an element) can lag behind the CSS.
        this.box.setOrigin(0, 0).setPosition(footer.x, rowCenter - rowH / 2);
        this.sendBtn.resize(sendW, rowH, m.type.button).setPosition(footer.x + footer.w - sendW / 2, rowCenter);
    }
}
