import {HOST_CENTER_X, HOST_WIDTH} from '../../../../constants.js';
import {createAvatar} from '../../../../core/characters.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';
import {addNameplate} from '../../../../core/ui/Nameplate.js';
import {addContinueButton} from '../../../../core/ui/continue.js';
import {getNarration} from '../../../../core/narration/index.js';
import {goodbyeKeys, goodbyeText} from '../../quips.js';
import {drawTeamTotals} from '../../../../core/ui/standings.js';
import {fitOneLine} from '../../../../core/ui/textFit.js';
import {burst, fadeIn, popIn} from '../../../../core/ui/motion.js';
import {REVEAL_MS, staggerDelays} from '../../../../core/ui/motionMath.js';

const HEADLINES = {
    Humans: 'The humans win the night!',
    AI: 'The AI wins the night!',
    Tie: 'A perfect tie!',
};

// The end of the night: the Humans vs AI totals, who won, and who was an AI all along (the Highlights came just before).
export class GameNightHostFinale extends HostStage {
    constructor() {
        super('GameNightHostFinale');
    }

    build() {
        const {winner, teams = {humans: 0, ai: 0}, roles = [], names = []} = this.session.state.data ?? {};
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
        // The names players gave when they joined, seen here for the first time: a line under the alias, for everyone at the
        // same height, so the column closes up when nobody gave one.
        const realNames = new Map(names.map(({playerId, name}) => [playerId, name]));
        const named = realNames.size > 0;
        shown.forEach((role, i) => {
            const player = byId.get(role.playerId);
            const x = startX + i * gap;
            popIn(this, createAvatar(this, x, 344, 100, player), {delay: delays[i], duration: 300});
            fadeIn(this, addNameplate(this, x, named ? 412 : 420, player, {maxWidth: gap - 8, fontSize: 18}), {delay: delays[i]});
            if (realNames.has(role.playerId)) {
                const real = this.add.text(x, 440, '', textStyle('name', {fontSize: '20px', color: COLORS.gold})).setOrigin(0.5);
                fitOneLine(real, realNames.get(role.playerId), gap - 12, 20, 14);
                fadeIn(this, real, {delay: delays[i] + 150});
            }
            const [label, color, hex] = role.wasBot ? ['AI', COLORS.green, HEX.green]
                : role.saboteur ? ['SABOTEUR', COLORS.gold, HEX.gold] : ['HUMAN', COLORS.text, HEX.border];
            const chip = this.platedText(x, named ? 474 : 466, label, textStyle('meta', {fontSize: '22px', color}), {padX: 12, padY: 4, look: {fill: HEX.surface, edge: hex, edgeAlpha: 1, radius: 12}});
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

        addContinueButton(this, HOST_CENTER_X, this.reserveFooter(), 'Back to lobby', {width: 340});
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
