import {HOST_CENTER_X, HOST_HEIGHT, HOST_WIDTH} from '../../../../constants.js';
import {createAvatar} from '../../../../core/characters.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';
import {addNameplate} from '../../../../core/ui/Nameplate.js';
import {createTextButton} from '../../../../core/ui/Button.js';
import {addContinueButton} from '../../continue.js';
import {getNarration} from '../../../../core/narration/index.js';
import {goodbyeKeys, goodbyeText} from '../../quips.js';
import {drawTeamTotals} from '../../standings.js';
import {burst, fadeIn, popIn} from '../../../../core/ui/motion.js';
import {REVEAL_MS, staggerDelays} from '../../../../core/ui/motionMath.js';

const HEADLINES = {
    Humans: 'The humans win the night!',
    AI: 'The AI wins the night!',
    Tie: 'A perfect tie!',
};

// How long the highlights stay up before the winner is shown (the host can move on sooner).
const HIGHLIGHTS_MS = 14000;

// The end of the night: first the night's highlights (each game's best moment and a few awards), then the Humans vs
// AI totals, who won, and who was an AI all along.
export class GameNightHostFinale extends HostStage {
    constructor() {
        super('GameNightHostFinale');
    }

    build() {
        const {highlights = [], superlatives = []} = this.session.state.data ?? {};
        this.page = [];
        // Phaser reuses the scene object: a new visit starts on the highlights again.
        this.resultsShown = false;
        if (highlights.length || superlatives.length) {
            this.showHighlights(highlights, superlatives);
            const visit = this.visit;
            this.time.delayedCall(HIGHLIGHTS_MS, () => {
                if (this.isCurrent(visit)) this.showResults();
            });
        } else {
            this.showResults();
        }
    }

    /** Adds `item` to the page on show, so the page can be cleared as a whole. */
    keep(item) {
        this.page.push(item);
        if (item.plate) this.page.push(item.plate);
        return item;
    }

    /** Each game's best moment on a card, then the awards with their players. */
    showHighlights(highlights, superlatives) {
        this.setTitle("Tonight's highlights");
        const top = this.headerBottom + 14;
        const cards = highlights.slice(0, 4);
        const cardGap = 20;
        const cardW = cards.length ? Math.min(380, (HOST_WIDTH - 100 - cardGap * (cards.length - 1)) / cards.length) : 0;
        const cardH = 236;
        const cardsLeft = HOST_CENTER_X - (cards.length * cardW + (cards.length - 1) * cardGap) / 2;
        const delays = staggerDelays(cards.length + superlatives.length, {start: 200, step: 160, duration: 300, budget: REVEAL_MS - 200});

        cards.forEach((h, i) => {
            const x = cardsLeft + i * (cardW + cardGap);
            const card = this.add.container(0, 0);
            const plate = drawPlate(this.add.graphics(), x, top, cardW, cardH, {alpha: 0.92, edge: HEX.cyan, edgeAlpha: 0.6, radius: 16});
            const wrap = {width: cardW - 32, useAdvancedWrap: true};
            const game = this.add.text(x + cardW / 2, top + 14, h.game.toUpperCase(), textStyle('meta', {fontSize: '15px', color: COLORS.cyan})).setOrigin(0.5, 0);
            const title = this.add.text(x + cardW / 2, game.y + game.height + 4, h.title, textStyle('instruction', {fontSize: '24px', color: COLORS.gold})).setOrigin(0.5, 0);
            const text = this.add.text(x + cardW / 2, title.y + title.height + 10, h.text, textStyle('instruction', {
                fontSize: '22px', align: 'center', wordWrap: wrap, stroke: undefined, strokeThickness: 0,
            })).setOrigin(0.5, 0);
            const detail = this.add.text(x + cardW / 2, text.y + text.height + 8, h.detail ?? '', textStyle('name', {
                fontSize: '17px', color: COLORS.textMuted, align: 'center', wordWrap: wrap,
            })).setOrigin(0.5, 0);
            const by = h.alias ? this.add.text(x + cardW / 2, top + cardH - 14, `— ${h.alias}`, textStyle('name', {fontSize: '19px'})).setOrigin(0.5, 1) : null;
            // A long answer shrinks rather than running off its card.
            const room = cardH - (title.y + title.height + 10 - top) - (by ? 44 : 16) - detail.height;
            if (text.height > room) text.setFontSize(Math.max(15, Math.floor(22 * room / text.height)));
            detail.setY(text.y + text.height + 8);
            card.add([plate, game, title, text, detail, by].filter(Boolean));
            this.keep(card);
            fadeIn(this, card, {delay: delays[i]});
        });

        const byId = new Map(this.session.roster.map(player => [player.id, player]));
        const awards = superlatives.filter(s => byId.has(s.playerId));
        const rowY = cards.length ? top + cardH + 26 : top + 20;
        const gap = Math.min(290, (HOST_WIDTH - 120) / Math.max(awards.length, 1));
        const startX = HOST_CENTER_X - ((awards.length - 1) * gap) / 2;
        if (awards.length) {
            const rowW = awards.length * gap + 20;
            this.keep(drawPlate(this.add.graphics(), HOST_CENTER_X - rowW / 2, rowY, rowW, 236, {alpha: 0.88}));
        }
        awards.forEach((award, i) => {
            const x = startX + i * gap;
            const delay = delays[cards.length + i];
            const title = this.keep(this.add.text(x, rowY + 12, award.title, textStyle('instruction', {
                fontSize: '22px', color: COLORS.gold, align: 'center', wordWrap: {width: gap - 16, useAdvancedWrap: true},
            })).setOrigin(0.5, 0));
            const avatar = this.keep(createAvatar(this, x, rowY + 104, 84, byId.get(award.playerId)));
            const name = this.keep(addNameplate(this, x, rowY + 170, byId.get(award.playerId), {maxWidth: gap - 16, fontSize: 18}));
            const reason = this.keep(this.add.text(x, rowY + 200, award.reason, textStyle('name', {
                fontSize: '16px', color: COLORS.textMuted, align: 'center', wordWrap: {width: gap - 16, useAdvancedWrap: true},
            })).setOrigin(0.5, 0));
            fadeIn(this, [title, name, reason], {delay});
            popIn(this, avatar, {delay, duration: 300});
        });

        this.keep(createTextButton(this, HOST_CENTER_X, HOST_HEIGHT - 48, 'And the winner is...', () => this.showResults(),
            {width: 380, height: 60, fontSize: '24px', variant: 'primary'}));
    }

    /** The winner, the totals and every role, then the goodbye. Shown once. */
    showResults() {
        if (this.resultsShown) return;
        this.resultsShown = true;
        this.page.forEach(item => item.active !== false && item.destroy());
        this.page = [];

        const {winner, teams = {humans: 0, ai: 0}, roles = []} = this.session.state.data ?? {};
        this.setTitle(HEADLINES[winner] ?? 'Game over');

        drawTeamTotals(this, teams, {cx: HOST_CENTER_X, y: this.headerBottom + 16, width: 600});
        this.celebrate(winner);

        const byId = new Map(this.session.roster.map(player => [player.id, player]));
        const shown = roles.filter(role => byId.has(role.playerId));
        const gap = Math.min(170, (HOST_WIDTH - 140) / Math.max(shown.length, 1));
        const startX = HOST_CENTER_X - ((shown.length - 1) * gap) / 2;
        // Everyone on one plate; each role is a chip in its team's color under the name.
        const rowW = Math.max(shown.length * gap, 360) + 20;
        drawPlate(this.add.graphics(), HOST_CENTER_X - rowW / 2, 282, rowW, 216);
        // Everyone comes in left to right, the same way whatever they were; then the goodbye.
        const delays = staggerDelays(shown.length, {start: 300, step: 140, duration: 300, budget: REVEAL_MS - 300});
        shown.forEach((role, i) => {
            const player = byId.get(role.playerId);
            const x = startX + i * gap;
            popIn(this, createAvatar(this, x, 344, 100, player), {delay: delays[i], duration: 300});
            fadeIn(this, addNameplate(this, x, 420, player, {maxWidth: gap - 8, fontSize: 18}), {delay: delays[i]});
            const [label, color, hex] = role.wasBot ? ['AI', COLORS.green, HEX.green]
                : role.saboteur ? ['SABOTEUR', COLORS.gold, HEX.gold] : ['HUMAN', COLORS.text, HEX.border];
            const chip = this.platedText(x, 466, label, textStyle('meta', {fontSize: '22px', color}), {padX: 12, padY: 4, look: {fill: HEX.surface, edge: hex, edgeAlpha: 1, radius: 12}});
            // With many players a long role shrinks to its column.
            if (chip.width > gap - 34) chip.setFontSize(Math.max(14, Math.floor(22 * (gap - 34) / chip.width)));
            fadeIn(this, chip, {delay: delays[i] + 150});
        });

        const {goodbye} = this.session.state.data ?? {};
        const farewell = this.platedText(HOST_CENTER_X, 556, goodbyeText(goodbye), textStyle('instruction', {
            fontSize: '28px', color: COLORS.gold, align: 'center', wordWrap: {width: 1080, useAdvancedWrap: true},
        }), {padX: 26, padY: 10});
        fadeIn(this, farewell, {delay: (delays.at(-1) ?? 300) + 400});
        getNarration(this.game).enqueue(goodbyeKeys(goodbye), {occurrence: 'finale'});

        addContinueButton(this, HOST_CENTER_X, HOST_HEIGHT - 80, 'Back to lobby', {width: 340});
    }

    /** Confetti once, on entry, in the winning side's colours (gold and both for a tie). None under reduced motion. */
    celebrate(winner) {
        const colors = winner === 'Humans' ? [HEX.cyan, HEX.gold, 0xffffff]
            : winner === 'AI' ? [HEX.green, HEX.gold, 0xffffff]
                : [HEX.gold, HEX.cyan, HEX.green];
        const y = this.headerBottom + 76;
        [[HOST_CENTER_X, 0], [HOST_CENTER_X - 360, 250], [HOST_CENTER_X + 360, 450], [HOST_CENTER_X, 700]].forEach(([x, delay]) =>
            burst(this, x, y, {count: 16, radius: 140, colors, size: 7, depth: 5, delay}));
    }
}
