import {buzz} from '../../../../core/haptics.js';
import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {COLORS} from '../../../../core/theme.js';
import {createTextButton} from '../../../../core/ui/Button.js';
import {cardGridHeight, createChoiceCard, layoutCardGrid} from '../../../../core/ui/ChoiceCard.js';
import {PhoneChat, splitForChat} from '../../../../core/ui/PhoneChat.js';
import {lockIn, pickCards, sendChat} from '../../api.js';
import {MentionPicker} from '../../mentions.js';
import {createPicks} from '../../picks.js';
import {pickHint, saidThisRound, tooManyForAVote, worthNow} from '../../rounds.js';

// Under this height a screen with the chat has no room for the Lock in button too (a keyboard is up).
const ROOM_TO_LOCK_IN = 260;

// Tap every card you think an AI wrote (never your own), then lock in. The button shows what each right one still pays,
// which falls every second. From the second round on the room's chat sits under the cards.
export class TuringTownPlayerLineup extends PlayerStage {
    constructor() {
        // The chat has a text box, so ESC must not drop the player out.
        super('TuringTownPlayerLineup', {escapeLeaves: false});
    }

    build() {
        const data = this.session.state.data ?? {};
        this.hint = pickHint(data);
        this.picks = createPicks();
        this.picks.restore(this.session.yours());
        this.locking = false;
        this.mentionTimer = null;
        this.promptText = this.addText(data.prompt ?? '', {fontStyle: '800', align: 'center'}).setColor(COLORS.gold);
        this.statusText = this.addText('', {align: 'center'});
        this.cards = [];
        this.lockBtn = createTextButton(this, 0, 0, '', () => this.lockIn(), {variant: 'primary'});
        this.setActions([this.lockBtn]);
        this.showWorth(this.session.msLeft());

        this.chat = null;
        this.mentions = null;
        if (data.chat) this.openChat();

        this.drawCards();
        this.showHint();
        // Which card is this player's own arrives just after the screen opens (only this phone is told).
        this.listen(this.session, 'yours', () => {
            this.picks.restore(this.session.yours());
            this.drawCards();
            this.showHint();
        });
    }

    openChat() {
        this.chat = new PhoneChat(this, {
            send: text => sendChat(this.session, text),
            shows: message => saidThisRound(message, this.session.state),
            onStatus: (text, color) => this.setStatus(text, color),
            onMessage: message => this.notifyIfMentioned(message),
            onKeyDown: e => this.mentions?.onKey(e) ?? false,
            beforeSend: () => this.mentions?.close(),
            onSent: () => this.showHint(),
            // A narrow box keeps the short hint, so it is never cut off mid-word.
            placeholder: width => width < 280 ? 'Say something…' : 'Say something... (@ to mention)',
        });
        this.mentions = new MentionPicker(this.session, this.chat);
    }

    drawCards() {
        this.cards.forEach(card => card.destroy());
        const own = this.session.yours()?.answers?.[0] ?? null;
        // Numbered as on the TV, so the room can talk about "number 3".
        this.cards = (this.session.state.data?.cards ?? []).map(({id, text}) => {
            const card = createChoiceCard(this, `${id}. ${text}${id === own ? ' (yours)' : ''}`, () => this.tap(id), {dim: id === own});
            card.cardId = id;
            return card.setPicked(this.picks.selected.includes(id));
        });
    }

    /** Marks a card or takes the mark back. The server hears of every change, so marks count even if time runs out. */
    async tap(id) {
        if (this.picks.locked || this.locking) return;
        if (id === this.session.yours()?.answers?.[0]) {
            this.setStatus('That one is yours. Pick another.', COLORS.danger);
            return;
        }
        this.picks.toggle(id);
        this.markCards();
        buzz(30);
        this.showHint();

        const visit = this.visit;
        const ids = this.picks.selected;
        const ticket = this.picks.send();
        let refused = false;
        const taken = await this.send(async () => {
            try {
                await pickCards(this.session, ids);
            } catch (err) {
                refused = true;
                throw err;
            }
            // Noted even when a newer change is on its way: if that one is refused, this is what the server has.
            if (this.isCurrent(visit)) this.picks.take(ticket, ids);
        }, {latest: 'pick'});
        // Only the newest change is taken back: an older one that failed is already part of a newer selection.
        if (taken || !refused || !this.isCurrent(visit) || this.picks.selected !== ids || this.picks.locked || this.locking) return;
        this.picks.undo();
        this.markCards();
    }

    async lockIn() {
        if (this.picks.locked || this.locking) return;
        if (!this.picks.selected.length) {
            this.setStatus('Tap a card first.', COLORS.danger);
            return;
        }
        const visit = this.visit;
        this.locking = true;
        const taken = await this.send(() => lockIn(this.session, this.picks.selected), {latest: 'pick'});
        if (!this.isCurrent(visit)) return;
        this.locking = false;
        if (!taken) return;
        this.picks.lock();
        buzz(60);
        this.showHint();
    }

    markCards() {
        this.cards.forEach(card => card.setPicked(this.picks.selected.includes(card.cardId)));
    }

    tickTimer(ms) {
        super.tickTimer(ms);
        // The first tick comes before build(), when the button can still be the last visit's (destroyed) one.
        if (this.lockBtn?.active) this.showWorth(ms);
    }

    showWorth(ms) {
        const label = `Lock in: ${worthNow(this.session.state.data ?? {}, ms)} a card`;
        if (label === this.lockLabel && this.lockBtn === this.labelled) return;
        this.lockLabel = label;
        this.labelled = this.lockBtn;
        this.lockBtn.setLabel(label);
    }

    /** What to do now, unless something more urgent (a refusal, a mention) has the line. */
    showHint() {
        const data = this.session.state.data ?? {};
        const count = this.picks.selected.length;
        if (this.picks.locked) this.setStatus('Locked in! Waiting for the others.', COLORS.green);
        else if (!count) this.setStatus(this.hint);
        else if (tooManyForAVote(data, this.session.yours()?.answers?.[0], count)) this.setStatus('That many is no vote for the win. Pick fewer.', COLORS.gold);
        else this.setStatus(`${count} marked. A wrong one costs ${data.scoring?.wrongCost ?? 0}.`);
    }

    /** Someone @mentioned you: say so, and buzz the phone if it can. */
    notifyIfMentioned(message) {
        const me = this.session.you;
        if (!me || message.playerId === me.id || !message.mentions?.includes(me.id)) return;
        buzz([120, 60, 120]);
        const words = `${message.alias} mentioned you`;
        this.setStatus(words, COLORS.gold);
        this.mentionTimer?.remove();
        this.mentionTimer = this.time.delayedCall(4000, () => {
            // Something newer on the line (a refusal) stays.
            if (this.statusText.text === words) this.showHint();
        });
    }

    layout(m) {
        this.lockBtn.setVisible(!this.picks.locked && !(this.chat && (m.keyboard > 0 || m.height < ROOM_TO_LOCK_IN)));
        // On a phone on its side the button and the chat's box share one row: every row counts when the cards are tapped
        // against the clock.
        const oneRow = !!this.chat && m.columns === 2 && this.lockBtn.visible;
        const {content, footer} = this.frame(m, {extra: this.chat && !oneRow ? this.chat.rowHeight(m) : 0});
        const gap = m.space.md;
        const colsFor = width => width >= (m.compact ? 400 : 520) ? Math.min(2, this.cards.length) : 1;
        const statusRoom = width => {
            this.fitBlock(this.promptText, m.type.heading, width);
            this.fitBlock(this.statusText, m.type.body, width);
            return Math.max(this.statusText.height, m.cls === 'phone' ? Math.ceil(m.type.body * 2.7) : 0);
        };
        let main = content;
        if (this.chat) {
            // The cards come first: the chat log gets the height they leave.
            const need = statusRoom(content.w) + this.promptText.height + 2 * gap + cardGridHeight(this.cards, content.w, colsFor(content.w), m);
            const split = splitForChat(m, content, need);
            main = split.main;
            // The @mention list can grow up to the top of the card, then scrolls.
            this.mentions.setMaxHeight(Math.max(120, footer.y - content.y));
            this.chat.layout(m, split.feed, oneRow ? {...footer, x: split.feed.x, w: split.feed.w} : footer);
            if (oneRow) {
                this.lockBtn.resize(main.w, m.button.height, m.type.button).setPosition(main.cx, footer.y + footer.h / 2);
                this.actionsBox = {...this.actionsBox, x: main.x, w: main.w};
            }
        }

        // The status stays put over the cards, which scroll: a refusal must be seen wherever the list is. On a phone it
        // always has room for two lines, so the cards do not move under a finger when its words change.
        const statusH = statusRoom(main.w);
        const used = statusH + gap;
        const box = {...main, y: main.y + used, h: Math.max(40, main.h - used)};
        // The TV shows the prompt too, so where not everything fits the answers come first and the prompt ends the list.
        const fits = this.promptText.height + gap + cardGridHeight(this.cards, box.w, colsFor(box.w), m) <= box.h;
        const total = layoutCardGrid(this, this.cards, box, colsFor(main.w), m, {[fits ? 'before' : 'after']: [this.promptText]});
        // A short list is centred, and the status sits right over it.
        this.statusText.setPosition(main.cx, box.y + Math.max(0, (box.h - total) / 2) - gap - statusH / 2);
    }
}
