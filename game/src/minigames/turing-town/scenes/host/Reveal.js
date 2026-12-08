import {HOST_CENTER_X} from '../../../../constants.js';
import {createAvatar} from '../../../../core/characters.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {getNarration} from '../../../../core/narration/index.js';
import {endingKey} from '../../narration.js';
import {COLORS, readableOn, textStyle} from '../../../../core/theme.js';
import {narrationEntry} from '../../../../narration/registry.js';
import {addMeter} from './meter.js';
import {fadeIn, popIn} from '../../../../core/ui/motion.js';

// The result of the vote. This is the first time anyone learns whether a player was a bot.
export class TuringTownHostReveal extends HostStage {
    constructor() {
        super('TuringTownHostReveal');
    }

    build() {
        const {eliminated, wasBot, tally = [], final, meter = []} = this.session.state.data ?? {};
        this.setTitle(final ? 'The verdict' : 'Suspicion meter');

        // Before the final vote nobody leaves: the votes only move the meter. It fits between the header and the
        // narration caption, so the caption never covers a bar.
        if (!final) {
            this.speak('meter', this.session.state.data.hostLine);
            const top = this.headerBottom + 24;
            const rowHeight = Math.min(60, (this.narrationTop - 24 - top) / Math.max(meter.length, 1));
            addMeter(this, meter, {y: top + rowHeight / 2, rowHeight});
            return;
        }

        // Exactly one ending line, chosen from the server's result; its words show under the verdict.
        const ending = endingKey(this.session.state.data);
        getNarration(this.game).enqueue([ending], {occurrence: 'ending'});

        // Staged: who, then their name, a beat, then the verdict. The timing is the same for a bot and a human, so the
        // pause gives nothing away; the narration is not held back for it.
        if (eliminated) {
            popIn(this, createAvatar(this, HOST_CENTER_X, 230, 190, eliminated), {duration: 320});
            fadeIn(this, this.platedText(HOST_CENTER_X, 372, eliminated.alias, textStyle('title', {
                fontSize: '44px', color: readableOn(eliminated.color, COLORS.bgDeep),
            })), {delay: 350});
            fadeIn(this, this.platedText(HOST_CENTER_X, 432, wasBot ? 'was an AI BOT!' : 'was a human...', textStyle('title', {
                fontSize: '40px', color: wasBot ? COLORS.green : COLORS.danger,
            })), {delay: 900, duration: 300});
        } else {
            fadeIn(this, this.platedText(HOST_CENTER_X, 270, 'No verdict!\nThe bots slip away.', textStyle('title', {fontSize: '48px', align: 'center'})),
                {delay: 300, duration: 300});
        }

        const endingLine = this.platedText(HOST_CENTER_X, 514, narrationEntry(ending).transcript, textStyle('instruction', {
            fontSize: '28px', color: COLORS.gold, align: 'center', wordWrap: {width: 1080, useAdvancedWrap: true},
        }));

        const lines = tally.map(t => `${t.alias}: ${t.votes} ${t.votes === 1 ? 'vote' : 'votes'}`).join('     ');
        const votes = this.platedText(HOST_CENTER_X, 0, lines || 'Nobody voted.', textStyle('instruction', {
            fontSize: '26px', align: 'center', wordWrap: {width: 1080, useAdvancedWrap: true},
        }));
        // Under the ending line, however many lines that took.
        votes.setOrigin(0.5, 0).setY(590);
        fadeIn(this, endingLine, {delay: 1300});
        fadeIn(this, votes, {delay: 1500});
    }
}
