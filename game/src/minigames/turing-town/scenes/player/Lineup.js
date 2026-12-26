import {buzz} from '../../../../core/haptics.js';
import {CAN_CHANGE, PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {COLORS} from '../../../../core/theme.js';
import {cardGridHeight, createChoiceCard, layoutCardGrid} from '../../../../core/ui/ChoiceCard.js';
import {PhoneChat, splitForChat} from '../../../../core/ui/PhoneChat.js';
import {pickCard, sendChat} from '../../api.js';
import {MentionPicker} from '../../mentions.js';
import {createPicks} from '../../picks.js';
import {pickHint, saidThisRound} from '../../rounds.js';

// Tap the card the AI wrote (never your own). You can change your pick until everyone is done. From the second round on the
// room's chat sits under the cards, to argue and to bluff in.
export class TuringTownPlayerLineup extends PlayerStage {
    constructor() {
        // The chat has a text box, so ESC must not drop the player out.
        super('TuringTownPlayerLineup', {escapeLeaves: false});
    }

    build() {
        const data = this.session.state.data ?? {};
        this.hint = pickHint(data);
        this.picks = createPicks(this.session.yours()?.choice ?? null);
        this.mentionTimer = null;
        this.promptText = this.addText(data.prompt ?? '', {fontStyle: '800', align: 'center'}).setColor(COLORS.gold);
        this.statusText = this.addText('', {align: 'center'});
        this.cards = [];

        this.chat = null;
        this.mentions = null;
        if (data.chat) this.openChat();

        this.drawCards();
        this.showHint();
        // Which card is this player's own arrives just after the screen opens (only this phone is told).
        this.listen(this.session, 'yours', () => {
            this.picks.restore(this.session.yours()?.choice);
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
            const card = createChoiceCard(this, `${id}. ${text}${id === own ? ' (yours)' : ''}`, () => this.pick(id), {dim: id === own});
            card.cardId = id;
            return card.setPicked(id === this.picks.picked);
        });
    }

    async pick(id) {
        const visit = this.visit;
        const ticket = this.picks.send();
        const taken = await this.send(async () => {
            await pickCard(this.session, id);
            if (!this.isCurrent(visit)) return;
            // Marked even when a newer pick is on its way: if that one is refused, this is the one the server has.
            this.picks.take(ticket, id);
            this.cards.forEach(card => card.setPicked(card.cardId === this.picks.picked));
        }, {latest: 'pick'});
        if (!taken) return;
        buzz(30);
        this.showHint();
    }

    /** What to do now, unless something more urgent (a refusal, a mention) has the line. */
    showHint() {
        if (this.picks.picked === null) this.setStatus(this.hint);
        else this.setStatus(`You picked number ${this.picks.picked}. ${CAN_CHANGE}`, COLORS.green);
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
        const {content, footer} = this.frame(m, {extra: this.chat ? this.chat.rowHeight(m) : 0});
        const gap = m.space.md;
        const colsFor = width => width >= 520 ? Math.min(2, this.cards.length) : 1;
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
            this.chat.layout(m, split.feed, footer);
        }

        // The status stays put over the cards, which scroll: a refusal must be seen wherever the list is. On a phone it
        // always has room for two lines, so the cards do not move under a finger when its words change.
        const statusH = statusRoom(main.w);
        const used = statusH + gap;
        const box = {...main, y: main.y + used, h: Math.max(40, main.h - used)};
        const total = layoutCardGrid(this, this.cards, box, colsFor(main.w), m, {before: [this.promptText]});
        // A short list is centred, and the status sits right over it.
        this.statusText.setPosition(main.cx, box.y + Math.max(0, (box.h - total) / 2) - gap - statusH / 2);
    }
}
