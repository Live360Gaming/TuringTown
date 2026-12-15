import {HOST_CENTER_X, HOST_HEIGHT} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {COLORS, textStyle} from '../../../../core/theme.js';
import {drawOptions, drawQuestion, plateAround, showQuestionHeader} from './board.js';
import {fadeIn, popIn} from '../../../../core/ui/motion.js';

// How often the town cast reacts to a buzz (every question would wear thin).
const BUZZ_GAG_CHANCE = 0.4;

// The right answer in green, wrong picks in red, and how each buzz went.
export class ShoutOutHostAnswerReveal extends HostStage {
    constructor() {
        super('ShoutOutHostAnswerReveal');
    }

    build() {
        const data = this.session.state.data ?? {};
        const {correctId, attempts = [], leaders = []} = data;
        showQuestionHeader(this, data);
        // Nobody buzzed at all: the town cast fills the silence. After a buzz it chimes in now and then.
        if (attempts.length === 0) this.sayGag('nobody_buzzed', 'shout-out', 300);
        else if (Math.random() < BUZZ_GAG_CHANCE) this.sayGag(attempts.some(a => a.correct) ? 'buzz_right' : 'buzz_wrong', 'shout-out', 900);
        const wrong = new Set(attempts.filter(a => !a.correct && a.optionId).map(a => a.optionId));
        const bottom = drawQuestion(this, data.text ?? '');
        const cards = drawOptions(this, data.options ?? [], bottom + 20,
            option => option.id === correctId ? 'right' : wrong.has(option.id) ? 'wrong' : 'dim');
        // The right answer pops; then the result lines come in.
        const right = cards[(data.options ?? []).findIndex(option => option.id === correctId)];
        if (right) popIn(this, right, {from: 0.85, duration: 320});

        const winner = attempts.find(a => a.correct);
        const line = winner
            ? `${winner.alias} got it! +${winner.points}`
            : attempts.length ? 'Nobody got it!' : 'Nobody buzzed!';
        const misses = attempts.filter(a => !a.correct).map(a => `${a.alias} ${a.points}`);
        const top = leaders.filter(s => s.points !== 0).map((s, i) => `${i + 1}. ${s.alias} ${s.points}`).join('     ');

        // The lines stack up from the bottom, on one plate.
        const wrap = {width: 1080, useAdvancedWrap: true};
        const leadersText = this.add.text(HOST_CENTER_X, HOST_HEIGHT - 24, top, textStyle('name', {fontSize: '22px', color: COLORS.textMuted, align: 'center', wordWrap: wrap}))
            .setOrigin(0.5, 1);
        const missText = this.add.text(HOST_CENTER_X, leadersText.y - (top ? leadersText.height + 6 : 0), misses.length ? `Missed: ${misses.join(', ')}` : '',
            textStyle('name', {fontSize: '22px', color: COLORS.danger, align: 'center', wordWrap: wrap})).setOrigin(0.5, 1);
        const lineText = this.add.text(HOST_CENTER_X, missText.y - (misses.length ? missText.height + 8 : 0), line,
            textStyle('title', {fontSize: '34px', color: winner ? COLORS.green : COLORS.gold, align: 'center', wordWrap: wrap})).setOrigin(0.5, 1);
        fadeIn(this, [plateAround(this, [lineText, missText, leadersText]), lineText, missText, leadersText], {delay: 500});
        // A gag's caption ends above the result plate (plateAround pads it by 10), clear of the leaders line.
        this.gagBottom = lineText.getBounds().y - 10 - 12;
    }
}
