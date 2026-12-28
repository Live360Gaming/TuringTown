import {createAvatar} from '../../../../core/characters.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';
import {addNameplate} from '../../../../core/ui/Nameplate.js';
import {CAPTION_TOP, cardSlots, columnsFor, drawAnswerCard, drawCardFooter, drawPrompt, rowHeight} from '../../../../core/ui/AnswerCards.js';
import {animate, countUp, fadeIn, knockOut} from '../../../../core/ui/motion.js';
import {playSpeech} from '../../../../core/narration/index.js';

// An answer that wins every vote crashes into the others and knocks them off the screen, once the votes have counted up.
const CRASH_AT_MS = 900;

// When the narrator's line about the favourite comes up. The server keeps the result up long enough for the line read aloud
// from here, or after the sweep's gag (WittyBitsEngine.Narrator.cs: QuipStartMs, QuipAfterGagStartMs).
const QUIP_AT_MS = 1600;
// The town cast's gags start early enough to be heard to the end.
const SWEEP_GAG_AT_MS = CRASH_AT_MS + 500;
const CLOSE_GAG_AT_MS = 1200;
// How far the other favourites of a tie step back for it: still easy to read.
const TIED_ALPHA = 0.7;
// How far two big cards reach down with the strips under them.
const BIG_CARD_H = 310;

// A matchup won by one vote gets a town-cast gag now and then (every time would wear thin over a game).
const CLOSE_GAG_CHANCE = 0.5;
const isCloseCall = answers => {
    const votes = answers.map(a => a.votes).sort((a, b) => b - a);
    return votes.length >= 2 && votes[0] > 0 && votes[0] - votes[1] === 1;
};

// Who wrote what, the votes and the points. The answer with the most votes is highlighted.
export class WittyBitsHostMatchupResult extends HostStage {
    constructor() {
        super('WittyBitsHostMatchupResult');
    }

    build() {
        const {round, lastBit, index, count, prompt, answers = [], quip = null, quipAnswerId = null, quipAfterGag = false, quipSpeech = null} = this.session.state.data ?? {};
        this.setTitle(lastBit ? 'The Last Bit' : `Round ${round}: ${index + 1} of ${count}`);
        this.timerText.setVisible(false);

        const promptBottom = drawPrompt(this, prompt ?? '');
        const best = Math.max(...answers.map(a => a.votes), 0);
        const byId = new Map(this.session.roster.map(player => [player.id, player]));
        const big = answers.length <= 2;
        // Under a long prompt the cards give way, so that the narrator's caption (two lines at most) covers no name or points.
        let top = promptBottom + (big ? 36 : 24);
        let rowH = null;
        if (quip && big) top = Math.max(promptBottom + 12, Math.min(top, CAPTION_TOP - BIG_CARD_H));
        else if (quip) {
            const rows = Math.ceil(answers.length / columnsFor(answers.length));
            const free = (CAPTION_TOP - top - 51 - (rows - 1) * 56) / rows;
            rowH = Math.min(rowHeight(answers.length), Math.floor(free));
        }
        const slots = cardSlots(answers.length, top, {rowH});

        const cards = answers.map((answer, i) => {
            const slot = slots[i];
            const favourite = answer.votes === best && best > 0;
            const card = drawAnswerCard(this, {...slot, h: slot.h}, answer, {edge: favourite ? HEX.gold : HEX.border, highlight: favourite});

            // Under the card, on its own strip: the author, and what the answer earned.
            const player = byId.get(answer.authorId) ?? {id: answer.authorId, alias: answer.alias, color: COLORS.border, characterId: 'character_01'};
            const below = slot.y + slot.h / 2 + (big ? 50 : 28);
            const avatarSize = big ? 64 : 40;
            const stripH = big ? 80 : 46;
            // Staged: who wrote it (every card at once, bots and humans alike), then the votes and points count up.
            const footer = drawCardFooter(this, slot, below - stripH / 2, stripH);
            const avatar = createAvatar(this, slot.x - slot.w / 2 + avatarSize / 2 + 10, below, avatarSize, player);
            const plate = addNameplate(this, 0, below, player, {maxWidth: slot.w - avatarSize - 140, fontSize: big ? 20 : 16});
            plate.setX(slot.x - slot.w / 2 + avatarSize + 20 + plate.width / 2);

            const voteWord = v => `${v} vote${v === 1 ? '' : 's'}`;
            const first = this.add.text(slot.x + slot.w / 2 - 10, below - (big ? 14 : 0), big ? voteWord(answer.votes) : `+${answer.points}`, textStyle('meta', {fontSize: big ? '22px' : '20px', color: COLORS.text}))
                .setOrigin(1, 0.5);
            const second = big
                ? this.add.text(slot.x + slot.w / 2 - 10, below + 16, `+${answer.points}`, textStyle('meta', {fontSize: '26px', color: COLORS.gold})).setOrigin(1, 0.5)
                : null;
            fadeIn(this, [footer, avatar, plate, first, second], {delay: 400});
            if (big) countUp(this, first, 0, answer.votes, {delay: 700, duration: 700, format: voteWord});
            countUp(this, second ?? first, 0, answer.points, {delay: 700, duration: 700, format: v => `+${v}`});
            if (answer.sweep) {
                const sweep = this.platedText(slot.x, slot.y - slot.h / 2 - 4, 'CLEAN SWEEP!', textStyle('title', {fontSize: '26px', color: COLORS.gold}), {padY: 4}).setDepth(4);
                fadeIn(this, sweep, {delay: 1500, duration: 300});
            }
            return card;
        });

        // The narrator on the room's favourite. In a tie, the other favourites step back so it is clear which one it is about.
        const tied = quip ? cards.filter((_, i) => answers[i].votes === best && answers[i].id !== quipAnswerId) : [];
        const sayQuip = (delayMs = 0) => this.showWords(quip, delayMs, () => {
            if (quipSpeech) this.events.once('shutdown', playSpeech(this.game, quipSpeech));
            if (tied.length) animate(this, {targets: tied, alpha: TIED_ALPHA, duration: 300}, {final: () => tied.forEach(card => card.setAlpha(TIED_ALPHA))});
        });

        const winner = answers.findIndex(answer => answer.sweep);
        if (winner >= 0 && cards.length > 1) {
            cards[winner].setDepth(3);
            knockOut(this, cards[winner], cards.filter((_, i) => i !== winner), {
                delay: CRASH_AT_MS,
                onImpact: () => {
                    this.playSound('crash_sfx');
                },
            });
            if (!quip || quipAfterGag) this.sayGag('sweep', 'witty-bits', SWEEP_GAG_AT_MS, quipAfterGag ? sayQuip : null);
        } else if (!quip && isCloseCall(answers) && Math.random() < CLOSE_GAG_CHANCE) {
            this.sayGag('close_matchup', 'witty-bits', CLOSE_GAG_AT_MS);
        }
        // Once the votes have counted up, or after the sweep's gag.
        if (quip && !quipAfterGag) sayQuip(QUIP_AT_MS);
    }
}
