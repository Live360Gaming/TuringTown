import {HOST_CENTER_X, HOST_CENTER_Y} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';

// Everyone writes on their phone. The answers stay hidden until their matchup, so the TV only shows progress.
export class WittyBitsHostWriting extends HostStage {
    constructor() {
        super('WittyBitsHostWriting');
    }

    build() {
        const {round, lastBit} = this.session.state.data ?? {};
        this.setTitle(lastBit ? 'The Last Bit' : `Round ${round}`);
        this.setInstruction(lastBit ? 'Everyone answers the same prompt on their phone' : 'Write something funny on your phone');

        const hint = lastBit
            ? 'Every vote you get is worth points.'
            : round > 1 ? 'Points are doubled this round!' : 'Two prompts each. Make them laugh.';
        this.platedText(HOST_CENTER_X, HOST_CENTER_Y - 110, hint, textStyle('bodyOnArt', {fontSize: '32px', color: COLORS.gold}));

        if (lastBit) {
            const prompt = this.session.state.data?.assignments?.[0]?.text ?? '';
            this.platedText(HOST_CENTER_X, HOST_CENTER_Y - 10, prompt, textStyle('title', {
                fontSize: '34px', align: 'center', wordWrap: {width: 1000, useAdvancedWrap: true},
            }), {padX: 28, padY: 16, look: {edge: HEX.gold, edgeAlpha: 1}});
        }

        this.listen(this.session, 'progress', () => this.showProgress());
        this.showProgress();
        this.createRosterRow(HOST_CENTER_Y + 190);
    }

    showProgress() {
        const {done, total} = this.session.progress;
        this.setProgress(done, total);
    }
}
