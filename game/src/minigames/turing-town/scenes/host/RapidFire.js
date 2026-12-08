import {HOST_CENTER_X} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {textStyle} from '../../../../core/theme.js';
import {roundTitle} from '../../rounds.js';
import {createTable} from './table.js';

// Five questions on the TV while everyone answers on their phone. No answers are shown until the vote.
export class TuringTownHostRapidFire extends HostStage {
    constructor() {
        super('TuringTownHostRapidFire');
    }

    build() {
        this.setTitle(roundTitle(this.session.state));
        this.setInstruction('Answer all five on your phone. Everyone will see them.');
        const questions = this.session.state.data?.questions ?? [];
        // On a plate just under the header, so the words read over the diner and never meet the header.
        const block = this.platedText(HOST_CENTER_X, 0, questions.map((q, i) => `${i + 1}. ${q}`).join('\n'), textStyle('instruction', {
            fontSize: '26px', align: 'left', wordWrap: {width: 1080, useAdvancedWrap: true},
        }), {padX: 24, padY: 14});
        block.setOrigin(0.5, 0).setY(this.headerBottom + 26);

        createTable(this);

        this.listen(this.session, 'progress', () => this.showProgress());
        this.showProgress();
    }

    showProgress() {
        const {done, total} = this.session.progress;
        this.setProgress(done, total);
    }
}
