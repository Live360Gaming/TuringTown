import {HOST_CENTER_X, HOST_HEIGHT} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {HEX, textStyle} from '../../../../core/theme.js';
import {writingCue} from '../../data/cues.js';

// When the "hurry up" gag plays: this long before the writing time runs out.
const HURRY_MS = 20000;

// Everyone writes on their phone. The answers stay hidden until their matchup, so the TV shows who is
// playing and how many are done (the phones say what not to write, and hold the chat).
export class WittyBitsHostWriting extends HostStage {
    constructor() {
        super('WittyBitsHostWriting');
    }

    build() {
        const {round, lastBit} = this.session.state.data ?? {};
        this.setTitle(lastBit ? 'The Last Bit' : `Round ${round}`);
        const cue = writingCue({round, lastBit});
        if (cue) this.teach(cue);
        else this.setInstruction('Write something funny on your phone');
        // With 20 s left and someone still writing (the stage ends once everyone has), the town cast hurries them along.
        const left = this.session.msLeft();
        if (left != null && left > HURRY_MS) this.sayGag('writing_hurry', 'witty-bits', left - HURRY_MS);

        this.fillSilence('witty_writing', 'witty-bits', {after: lastBit ? 14000 : 22000});

        let top = this.headerBottom + 34;
        if (lastBit) {
            const prompt = this.session.state.data?.assignments?.[0]?.text ?? '';
            const plate = this.platedText(HOST_CENTER_X, 0, prompt, textStyle('title', {
                fontSize: '32px', align: 'center', wordWrap: {width: 1000, useAdvancedWrap: true},
            }), {padX: 28, padY: 14, look: {edge: HEX.gold, edgeAlpha: 1}});
            const h = plate.height + 28;
            plate.setY(top + h / 2);
            top += h + 16;
        }

        // Everyone, large, in the middle of what is left. The hurry gag's caption goes under them.
        this.createRosterRow((top + HOST_HEIGHT - 120) / 2, {size: 140});

        this.followProgress();
    }
}
