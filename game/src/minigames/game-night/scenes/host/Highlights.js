import {HOST_CENTER_X, HOST_WIDTH} from '../../../../constants.js';
import {createAvatar} from '../../../../core/characters.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';
import {addNameplate} from '../../../../core/ui/Nameplate.js';
import {addContinueButton} from '../../../../core/ui/continue.js';
import {fadeIn, popIn} from '../../../../core/ui/motion.js';
import {REVEAL_MS, staggerDelays} from '../../../../core/ui/motionMath.js';

// Before the Finale: each game's best moment on a card, then a few awards with their players. Nothing here says who
// is an AI (the server unmasks nobody until the Finale), so the avatars are the ones everyone has seen all night.
export class GameNightHostHighlights extends HostStage {
    constructor() {
        super('GameNightHostHighlights');
    }

    build() {
        const {highlights = [], superlatives = []} = this.session.state.data ?? {};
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
            fadeIn(this, this.add.container(0, 0, [plate, game, title, text, detail, by].filter(Boolean)), {delay: delays[i]});
        });

        const byId = new Map(this.session.roster.map(player => [player.id, player]));
        const awards = superlatives.filter(s => byId.has(s.playerId));
        const rowY = cards.length ? top + cardH + 26 : top + 20;
        const gap = Math.min(290, (HOST_WIDTH - 120) / Math.max(awards.length, 1));
        const startX = HOST_CENTER_X - ((awards.length - 1) * gap) / 2;
        if (awards.length) {
            const rowW = awards.length * gap + 20;
            drawPlate(this.add.graphics(), HOST_CENTER_X - rowW / 2, rowY, rowW, 236, {alpha: 0.88});
        }
        awards.forEach((award, i) => {
            const x = startX + i * gap;
            const delay = delays[cards.length + i];
            const title = this.add.text(x, rowY + 12, award.title, textStyle('instruction', {
                fontSize: '22px', color: COLORS.gold, align: 'center', wordWrap: {width: gap - 16, useAdvancedWrap: true},
            })).setOrigin(0.5, 0);
            const avatar = createAvatar(this, x, rowY + 104, 84, byId.get(award.playerId));
            const name = addNameplate(this, x, rowY + 170, byId.get(award.playerId), {maxWidth: gap - 16, fontSize: 18});
            const reason = this.add.text(x, rowY + 200, award.reason, textStyle('name', {
                fontSize: '16px', color: COLORS.textMuted, align: 'center', wordWrap: {width: gap - 16, useAdvancedWrap: true},
            })).setOrigin(0.5, 0);
            fadeIn(this, [title, name, reason], {delay});
            popIn(this, avatar, {delay, duration: 300});
        });

        addContinueButton(this, HOST_CENTER_X, this.reserveFooter(60), 'And the winner is...', {width: 380, height: 60, fontSize: '24px'});
        // The town cast looks back with everyone, once the cards are in.
        this.sayGag('highlights', 'game-night', 1200);
    }
}
