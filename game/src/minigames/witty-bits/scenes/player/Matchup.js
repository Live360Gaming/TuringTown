import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {createChoiceCard, layoutCardGrid} from '../../../../core/ui/ChoiceCard.js';
import {COLORS} from '../../../../core/theme.js';
import {myAnswers} from './Writing.js';
import {PhoneChat, splitForChat} from '../../../../core/ui/PhoneChat.js';
import {castVote, sendChat} from '../../api.js';


// Vote for the funnier answer. You can change your vote until time is up. Authors sit their own matchup out.
// The room's chat sits under the answers.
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
        this.chat = new PhoneChat(this, {send: text => sendChat(this.session, text), onStatus: (text, color) => {
            this.statusText.setText(text).setColor(color);
            this.relayout();
        }});

        const me = this.session.you?.id;
        if (!lastBit && authors.includes(me)) {
            this.statusText.setText('This one is yours!\nSit tight while the others vote.');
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
        const visit = this.visit;
        try {
            await castVote(this.session, answer.id);
            if (!this.isCurrent(visit)) return;
            this.markVote(card);
        } catch (err) {
            if (!this.isCurrent(visit)) return;
            this.statusText.setText(hubErrorMessage(err)).setColor(COLORS.danger);
        }
        this.relayout();
    }

    markVote(card) {
        this.cards.forEach(c => c.setPicked(false));
        card.setPicked(true);
        this.statusText.setText('Vote in! You can change it until time is up.').setColor(COLORS.green);
    }

    layout(m) {
        const {content, footer} = this.frame(m, {extra: this.chat.rowHeight(m)});
        const {main, feed} = splitForChat(m, content, this.cards.length > 0);
        this.chat.layout(m, feed, footer);

        this.fitBlock(this.promptText, m.type.heading + 2, main.w);
        this.fitBlock(this.statusText, this.cards.length ? m.type.body : m.type.heading, main.w);
        if (this.cards.length === 0) {
            this.stack([this.promptText, this.statusText], main);
            return;
        }
        // Two answers side by side when there is room, so they read as a head-to-head.
        const cols = main.w >= 520 ? Math.min(2, this.cards.length) : 1;
        layoutCardGrid(this, this.cards, main, cols, m, {before: [this.promptText, this.statusText], fontSize: m.type.heading});
    }
}
