import {CAN_CHANGE, PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {cardGridHeight, createChoiceCard, layoutCardGrid} from '../../../../core/ui/ChoiceCard.js';
import {COLORS} from '../../../../core/theme.js';
import {myAnswers} from './Writing.js';
import {PhoneChat, splitForChat} from '../../../../core/ui/PhoneChat.js';
import {castVote, sendChat} from '../../api.js';


// Vote for the funnier answer. You can change your vote until everyone is done. Authors sit their own matchup out.
// The room's chat opens under the answers once you have voted (at once for an author), so there is one thing to do at a time.
export class WittyBitsPlayerMatchup extends PlayerStage {
    constructor() {
        // The chat has a text box, so ESC must not drop the player out.
        super('WittyBitsPlayerMatchup', {escapeLeaves: false});
    }

    build() {
        const {lastBit, prompt, answers = [], authors = []} = this.session.state.data ?? {};
        this.promptText = this.addText(prompt ?? '', {fontStyle: '800', align: 'center'}).setColor(COLORS.gold);
        this.statusText = this.addText('', {align: 'center'});
        this.cards = [];
        this.chat = null;

        const me = this.session.you?.id;
        if (!lastBit && authors.includes(me)) {
            this.statusText.setText('This one is yours!\nSit tight while the others vote.');
            this.openChat();
            return;
        }

        const mine = myAnswers(this.session);
        this.statusText.setText(lastBit ? 'Vote for your favorite' : 'Tap the funnier answer');
        answers.filter(a => !a.missing).forEach(answer => this.cards.push(this.createCard(answer, lastBit && mine.has(answer.text))));
        // Back after a reconnect or a refresh: show the vote already cast.
        const voted = this.cards.find(card => card.answerId === this.session.yours()?.choice);
        if (voted) this.markVote(voted);
    }

    createCard(answer, own) {
        const card = createChoiceCard(this, own ? `${answer.text} (yours)` : answer.text, () => this.vote(answer, card), {dim: own});
        card.answerId = answer.id;
        return card;
    }

    async vote(answer, card) {
        if (await this.send(() => castVote(this.session, answer.id))) this.markVote(card);
    }

    openChat() {
        this.chat ??= new PhoneChat(this, {send: text => sendChat(this.session, text), onStatus: (text, color) => this.setStatus(text, color)});
    }

    markVote(card) {
        this.openChat();
        this.cards.forEach(c => c.setPicked(false));
        card.setPicked(true);
        this.setStatus(`Vote in! ${CAN_CHANGE}`, COLORS.green);
    }

    layout(m) {
        const {content, footer} = this.frame(m, {extra: this.chat ? this.chat.rowHeight(m) : 0});
        // Two answers side by side when there is room, so they read as a head-to-head.
        const colsFor = width => width >= 520 ? Math.min(2, this.cards.length) : 1;
        const fit = width => {
            this.fitBlock(this.promptText, m.type.heading + 2, width);
            this.fitBlock(this.statusText, this.cards.length ? m.type.body : m.type.heading, width);
        };
        let main = content;
        if (this.chat) {
            fit(content.w);
            // The answers come first: the chat log gets the height they leave.
            const need = this.cards.length === 0 ? null : this.promptText.height + this.statusText.height + 2 * m.space.md
                + cardGridHeight(this.cards, content.w, colsFor(content.w), m, {fontSize: m.type.heading});
            const split = splitForChat(m, content, need);
            main = split.main;
            this.chat.layout(m, split.feed, footer);
        }
        fit(main.w);
        if (this.cards.length === 0) {
            this.stack([this.promptText, this.statusText], main);
            return;
        }
        layoutCardGrid(this, this.cards, main, colsFor(main.w), m, {before: [this.promptText, this.statusText], fontSize: m.type.heading});
    }
}
