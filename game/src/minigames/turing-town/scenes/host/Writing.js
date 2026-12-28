import {HOST_CENTER_X} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {COLORS, textStyle} from '../../../../core/theme.js';
import {drawPrompt} from '../../../../core/ui/AnswerCards.js';
import {writingCue} from '../../data/cues.js';
import {roundTitle, writingNote} from '../../rounds.js';
import {createTable} from './table.js';

// The round's prompt, over the whole town sitting at the table. Everyone writes on their phone; the TV shows how many
// are done, never who (a bot that is always last would give itself away).
export class TuringTownHostWriting extends HostStage {
    constructor() {
        super('TuringTownHostWriting');
    }

    build() {
        const {data} = this.session.state;
        this.setTitle(roundTitle(data));
        const cue = writingCue(data);
        if (cue) this.teach(cue);
        else this.setInstruction('Answer on your phone.');

        const promptBottom = drawPrompt(this, data?.prompt ?? '');
        this.platedText(HOST_CENTER_X, promptBottom + 32, writingNote(data ?? undefined),
            textStyle('bodyOnArt', {fontSize: '24px', color: COLORS.gold})).setDepth(3);
        createTable(this);
        this.followProgress();
        this.fillSilence('town_writing', 'turing-town', {after: 14000, every: 24000});
    }
}
