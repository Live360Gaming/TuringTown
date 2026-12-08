import {HOST_CENTER_X, HOST_CENTER_Y} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';

// The question on the TV while everyone types a guess. The guesses stay hidden until the Spread.
export class CloseCallHostGuess extends HostStage {
    constructor() {
        super('CloseCallHostGuess');
    }

    build() {
        const {index = 0, count = 0, question = '', unit = ''} = this.session.state.data ?? {};
        this.setTitle(`Close Call · ${index + 1} of ${count}`);
        this.setInstruction('Type your guess on your phone. Closest wins!');

        this.platedText(HOST_CENTER_X, HOST_CENTER_Y - 70, question, textStyle('title', {
            fontSize: '40px', align: 'center', wordWrap: {width: 1000, useAdvancedWrap: true},
        }), {padX: 32, padY: 20, look: {edge: HEX.gold, edgeAlpha: 1}});
        this.platedText(HOST_CENTER_X, HOST_CENTER_Y + 50, unit === 'year' ? 'Guess the year' : `Answer in ${unit}`,
            textStyle('bodyOnArt', {fontSize: '30px', color: COLORS.gold}));

        this.listen(this.session, 'progress', () => this.showProgress());
        this.showProgress();
        this.createRosterRow(HOST_CENTER_Y + 190);
    }

    showProgress() {
        const {done, total} = this.session.progress;
        this.setProgress(done, total);
    }
}
