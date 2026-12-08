import {HOST_CENTER_X, HOST_HEIGHT, HOST_WIDTH} from '../../../../constants.js';
import {createAvatar} from '../../../../core/characters.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {COLORS, readableOn, textStyle} from '../../../../core/theme.js';
import {meterLine, roundTitle} from '../../rounds.js';
import {createTable} from './table.js';

// Players vote on their phones. The TV keeps the same table and seats, and shows how many votes are in,
// not who voted for whom.
export class TuringTownHostVoting extends HostStage {
    constructor() {
        super('TuringTownHostVoting');
    }

    build() {
        const {data} = this.session.state;
        const final = data?.kind === 'Final';
        this.setTitle(roundTitle(this.session.state));
        // The vote on the five questions: everyone's answers side by side.
        // The screen object is reused, so forget the last vote's counter.
        this.progressText = null;
        // How many have voted goes in the header (a count and a bar), clear of everything else.
        this.listen(this.session, 'progress', () => this.showProgress());
        if (data?.kind === 'RapidFire') {
            this.setInstruction('Who seems off? Tap them on your phone. Nobody leaves yet.');
            this.speak('tap', data.hostLine);
            this.showAnswers(data);
            this.showProgress();
            return;
        }

        this.setInstruction(final ? 'Final vote: who is the bot? This one decides it.' : 'Who do you suspect? This fills the meter.');
        if (final) this.speak('final', data.hostLine);
        const meter = meterLine(data?.meter);
        let y = this.headerBottom + 24;
        if (meter) {
            this.platedText(HOST_CENTER_X, y, meter, textStyle('meta', {fontSize: '20px'}), {padX: 14, padY: 6});
            y += 50;
        }
        this.progressText = this.platedText(HOST_CENTER_X, y, '', textStyle('instruction', {fontSize: '30px'}), {padX: 22, padY: 8});

        createTable(this);
        this.showProgress();
    }

    /**
     * Everyone's five answers in columns, one per player, between the header and the narration caption. The text
     * shrinks a step at a time until every column fits, so nothing hides under the caption.
     */
    showAnswers({questions = [], answers = []}) {
        const questionList = (this.session.state.data?.questions ?? questions);
        const top = this.headerBottom + 12;
        const bottom = Math.min(HOST_HEIGHT - 12, this.narrationTop - 12);
        const column = (HOST_WIDTH - 60) / Math.max(answers.length, 1);
        const avatar = Math.min(72, Math.max(48, (bottom - top) * 0.14));
        answers.forEach((entry, i) => {
            const x = 30 + column * (i + 0.5);
            const player = this.session.roster.find(p => p.id === entry.playerId);
            // A dark card behind each player's column, so the answers read against the diner.
            drawPlate(this.add.graphics(), x - column / 2 + 6, top, column - 12, bottom - top, {alpha: 0.9, edgeAlpha: 0.35});
            if (player) createAvatar(this, x, top + 8 + avatar / 2, avatar, player);
            const name = this.add.text(x, top + 14 + avatar, entry.alias, textStyle('name', {
                fontSize: '20px', color: readableOn(player?.color ?? COLORS.text, COLORS.bgDeep),
            })).setOrigin(0.5, 0);
            const lines = entry.answers.map((answer, n) => this.add.text(x, 0, `${questionList[n] ? `${n + 1}. ` : ''}${answer ?? '...'}`, textStyle('instruction', {
                fontSize: '20px', align: 'center', wordWrap: {width: column - 36, useAdvancedWrap: true},
            })).setOrigin(0.5, 0));
            const first = name.y + name.height + 10;
            const room = bottom - 10 - first;
            // Smaller text, then tighter gaps, until the five answers fit.
            let size = 20;
            let gap = 12;
            const total = () => lines.reduce((sum, t) => sum + t.height, 0) + gap * (lines.length - 1);
            while (total() > room && size > 14) {
                size--;
                gap = Math.max(4, gap - 1);
                lines.forEach(t => t.setFontSize(size));
            }
            let y = first + Math.max(0, (room - total()) / 2);
            lines.forEach(t => {
                t.setY(y);
                y += t.height + gap;
            });
        });
    }

    showProgress() {
        const {done, total} = this.session.progress;
        if (this.progressText) this.progressText.setText(total > 0 ? `${done} of ${total} voted` : '');
        else this.setProgress(done, total);
    }
}
