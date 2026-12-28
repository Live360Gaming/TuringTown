import {HOST_CENTER_X, HOST_WIDTH} from '../../../../constants.js';
import {createAvatar} from '../../../../core/characters.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {COLORS, HEX, readableOn, textStyle} from '../../../../core/theme.js';
import {addContinueButton} from '../../../../core/ui/continue.js';
import {fadeIn, popIn} from '../../../../core/ui/motion.js';
import {REVEAL_MS, staggerDelays} from '../../../../core/ui/motionMath.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {mostRobotic} from '../../rounds.js';

const LEFT = 40;
const PROMPT_W = 210;
const HEAD_H = 116;
const FOOTER_H = 64;

// The end of the game: who won, and every card under the player who wrote it, one column each and one row a round.
export class TuringTownHostResults extends HostStage {
    constructor() {
        super('TuringTownHostResults');
    }

    build() {
        const {winner, roles = [], standings = [], rounds = []} = this.session.state.data ?? {};
        const humansWon = winner === 'Humans';
        this.setTitle(humansWon ? 'The humans win!' : 'The AI wins!');
        const ending = humansWon ? 'The town accused an AI.' : 'The town let it get away.';
        this.setInstruction(`${ending} ${mostRobotic(rounds)}`.trim());

        const buttonY = this.reserveFooter(FOOTER_H);
        const top = this.headerBottom + 14;
        const bottom = buttonY - FOOTER_H / 2 - 14;
        const rowH = (bottom - top - HEAD_H) / Math.max(rounds.length, 1);
        const rowY = i => top + HEAD_H + i * rowH;

        // The prompts down the left, on the same plate as the rest.
        drawPlate(this.add.graphics(), LEFT, top, HOST_WIDTH - 2 * LEFT, bottom - top, {alpha: 0.9});
        const lines = this.add.graphics().lineStyle(1, HEX.border, 0.8);
        rounds.forEach((round, i) => {
            lines.lineBetween(LEFT + 12, rowY(i), HOST_WIDTH - LEFT - 12, rowY(i));
            const text = this.add.text(LEFT + 16, rowY(i) + rowH / 2, '', textStyle('body', {
                fontSize: '17px', color: COLORS.gold, wordWrap: {width: PROMPT_W - 26, useAdvancedWrap: true},
            })).setOrigin(0, 0.5);
            fitCell(text, round.prompt, rowH - 10);
        });

        // Player by player, left to right, each one the same way whatever it was.
        const byId = new Map(this.session.roster.map(player => [player.id, player]));
        const points = new Map(standings.map(standing => [standing.playerId, standing.points]));
        const colW = (HOST_WIDTH - 2 * LEFT - PROMPT_W - 8) / Math.max(roles.length, 1);
        const delays = staggerDelays(roles.length, {start: 200, step: 160, duration: 300, budget: REVEAL_MS - 200});
        roles.forEach((role, i) => {
            const x = LEFT + PROMPT_W + (i + 0.5) * colW;
            const player = byId.get(role.playerId) ?? {id: role.playerId, alias: role.alias, color: COLORS.border, characterId: 'character_01'};
            const column = [];
            if (role.wasBot) {
                column.push(this.add.graphics().fillStyle(HEX.green, 0.16).fillRoundedRect(x - colW / 2 + 3, top + 4, colW - 6, bottom - top - 8, 12));
            }
            popIn(this, createAvatar(this, x, top + 36, 60, player), {delay: delays[i], duration: 300});
            const name = this.add.text(x, top + 78, role.alias, textStyle('name', {fontSize: '18px', color: readableOn(player.color, COLORS.bgDeep)})).setOrigin(0.5);
            if (name.width > colW - 12) name.setScale((colW - 12) / name.width);
            const what = role.wasBot ? 'AI' : `${points.get(role.playerId) ?? 0} points`;
            column.push(name, this.add.text(x, top + 100, what, textStyle('name', {fontSize: '18px', color: role.wasBot ? COLORS.green : COLORS.text})).setOrigin(0.5));

            rounds.forEach((round, r) => {
                const card = round.cards.find(c => c.playerId === role.playerId);
                const picked = card?.picks > 0;
                const text = this.add.text(x, rowY(r) + (rowH - (picked ? 20 : 0)) / 2, '', textStyle('body', {
                    fontSize: '18px', align: 'center', color: card ? COLORS.text : COLORS.textDim, wordWrap: {width: colW - 16, useAdvancedWrap: true},
                })).setOrigin(0.5);
                fitCell(text, card?.text ?? '-', rowH - (picked ? 28 : 10));
                column.push(text);
                if (picked) {
                    column.push(this.add.text(x, rowY(r) + rowH - 14, `${card.picks} ${card.picks === 1 ? 'pick' : 'picks'}`,
                        textStyle('meta', {fontSize: '15px', color: COLORS.gold})).setOrigin(0.5));
                }
            });
            fadeIn(this, column, {delay: delays[i]});
        });

        // On to the next game of the night (or the finale).
        addContinueButton(this, HOST_CENTER_X, buttonY, 'Continue', {width: 320, fontSize: '30px'});

        // The town cast has its say on who won. The ending line may still be running from the Reveal; a gag never cuts in.
        // Its caption goes over the header, which has been read by then: at the bottom it would hide the round that decided it.
        this.gagBottom = this.headerBottom;
        this.sayGag(humansWon ? 'bot_caught' : 'bots_escaped', 'turing-town', 2500);
    }
}

/** Puts `words` in `text` no taller than `maxHeight`: smaller first, then cut with "…" (the full card was on screen before). */
function fitCell(text, words, maxHeight) {
    text.setText(words);
    for (let size = parseInt(text.style.fontSize, 10); text.height > maxHeight && size > 14; ) text.setFontSize(--size);
    let kept = words;
    while (text.height > maxHeight && kept.length > 4) {
        kept = kept.slice(0, -3).trimEnd();
        text.setText(`${kept}…`);
    }
}
