import {HOST_CENTER_X, HOST_HEIGHT} from '../../../../constants.js';
import {getNarration} from '../../../../core/narration/index.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';
import {cardSlots, drawAnswerCard, drawCardFooter, drawPrompt} from '../../../../core/ui/AnswerCards.js';
import {animate, burst, countUp, fadeIn, pulse} from '../../../../core/ui/motion.js';
import {shrinkToFit} from '../../../../core/ui/textFit.js';
import {narrationEntry} from '../../../../narration/registry.js';
import {endingKey} from '../../narration.js';
import {caughtByTie, LINE_AT_MS, PICKS_AT_MS, revealElapsed, roundTitle, TRUTH_AT_MS} from '../../rounds.js';

// The words on a human's card once the cards have turned: still readable, but the AI's stand out.
const DIMMED = 0.55;

const picksWord = n => `${n} ${n === 1 ? 'pick' : 'picks'}`;

// The cards turned over: how many picked each one, and which the AI wrote. Which player wrote a card stays secret until
// the Results. The last round's most-picked card is the town's verdict. The moments are in ../../rounds.js: timers, not
// tween delays, so the order holds under reduced motion too.
export class TuringTownHostReveal extends HostStage {
    constructor() {
        super('TuringTownHostReveal');
    }

    build() {
        const data = this.session.state.data ?? {};
        const {prompt, cards = [], final, accused, spotted = 0, players = 0} = data;
        this.setTitle(final ? 'The verdict' : roundTitle(data));
        this.timerText.setVisible(false);

        const slots = cardSlots(cards.length, drawPrompt(this, prompt ?? '') + 20);
        const verdict = caughtByTie(data) ? 'A tie counts: the AI is caught.' : 'ACCUSED';
        const shown = cards.map((card, i) => this.drawCard(card, slots[i], final && card.id === accused ? verdict : null));

        const top = Math.max(...slots.map(slot => slot.y + slot.h / 2)) + 66;
        const ending = final ? endingKey(data) : null;
        const line = ending ? narrationEntry(ending).transcript : `${spotted} of ${players} caught the AI.`;
        const label = this.platedText(HOST_CENTER_X, 0, line, textStyle('instruction', {
            fontSize: '28px', color: COLORS.gold, align: 'center', wordWrap: {width: 1080, useAdvancedWrap: true},
        })).setVisible(false);
        // Under a long prompt there is room for one line only.
        if (label.height > 48) label.setFontSize(24);
        label.setY(Math.min(top + label.height / 2, HOST_HEIGHT - 16 - label.height / 2));

        this.at(PICKS_AT_MS, late => shown.forEach(({card, picks}) => {
            picks.setVisible(true);
            if (late) return;
            fadeIn(this, picks);
            countUp(this, picks, 0, card.picks, {duration: 600, format: picksWord});
        }));
        this.at(TRUTH_AT_MS, late => {
            shown.forEach(item => this.turn(item, late));
            if (!late) this.playSound('crash_sfx');
        });
        this.at(LINE_AT_MS, late => {
            label.setVisible(true);
            if (!late) fadeIn(this, label);
            // Exactly one ending line, said once the cards are turned over.
            if (ending) getNarration(this.game).enqueue([ending], {occurrence: 'ending'});
        });
    }

    /** Runs `show(late)` at `ms` into the stage; at once, with `late` true, when this screen opened after that. */
    at(ms, show) {
        const wait = ms - revealElapsed(this.session.msIntoStage(), this.session.msLeft());
        if (wait <= 0) {
            show(true);
            return;
        }
        const visit = this.visit;
        this.time.delayedCall(wait, () => {
            if (this.isCurrent(visit)) show(false);
        });
    }

    /** One card with everything that comes out later still hidden. `verdict` is the badge on the accused card, or null. */
    drawCard(card, slot, verdict) {
        const face = drawAnswerCard(this, slot, card, {edge: HEX.border});
        const edge = this.add.graphics().lineStyle(verdict ? 8 : 5, card.wasAi ? HEX.green : verdict ? HEX.gold : HEX.border, 1)
            .strokeRoundedRect(-slot.w / 2, -slot.h / 2, slot.w, slot.h, 18).setVisible(false);
        // Part of the card, so it swells and dims with it.
        face.add(edge);

        const stripTop = slot.y + slot.h / 2 + 6;
        drawCardFooter(this, slot, stripTop, 42);
        const picks = this.add.text(slot.x + slot.w / 2 - 14, stripTop + 21, picksWord(card.picks), textStyle('meta', {fontSize: '22px', color: COLORS.gold}))
            .setOrigin(1, 0.5).setVisible(false);
        const truth = this.add.text(slot.x - slot.w / 2 + 14, stripTop + 21, card.wasAi ? 'AI' : 'HUMAN', textStyle('name', {
            fontSize: '24px', color: card.wasAi ? COLORS.green : COLORS.text,
        })).setOrigin(0, 0.5).setVisible(false);

        let badge = null;
        if (verdict) {
            badge = this.platedText(slot.x, slot.y - slot.h / 2 + 4, verdict, textStyle('name', {fontSize: '22px', color: COLORS.gold}),
                {padX: 14, padY: 3, look: {edge: HEX.gold, edgeAlpha: 1, alpha: 1}});
            // On the card's top edge, to the right: the card's number stays in view.
            shrinkToFit(badge, slot.w - 110, 22, 14);
            badge.setX(slot.x + slot.w / 2 - 34 - badge.width / 2).setDepth(2).setVisible(false);
        }
        return {card, slot, face, edge, picks, truth, badge};
    }

    /** Turns one card: who wrote it. Every card turns at the same moment. */
    turn({card, slot, face, edge, truth, badge}, late) {
        [edge, truth, badge].forEach(item => item?.setVisible(true));
        // The accused card keeps its light, whoever wrote it.
        const words = card.wasAi || badge ? [] : face.list.filter(item => item.type === 'Text');
        const dim = () => words.forEach(text => text.setAlpha(DIMMED));
        if (late) {
            dim();
            return;
        }
        fadeIn(this, [edge, truth, badge], {duration: 300});
        if (words.length) animate(this, {targets: words, alpha: DIMMED, duration: 300}, {final: dim});
        if (!card.wasAi) return;
        pulse(this, face, {scale: 1.06});
        burst(this, slot.x, slot.y, {count: 16, radius: slot.h * 0.75, colors: [HEX.green, HEX.cyan], size: 7});
    }
}
