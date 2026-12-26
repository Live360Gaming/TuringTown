import {HOST_CENTER_X, HOST_HEIGHT} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';
import {writingCue} from '../../data/cues.js';
import {createTvChat} from '../../../../core/ui/TvChat.js';

// When the "hurry up" gag plays: this long before the writing time runs out.
const HURRY_MS = 20000;

// Everyone writes on their phone. The answers stay hidden until their matchup, so the TV shows progress and the
// room's chat.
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

        const hint = lastBit
            ? 'Every vote you get is worth points.'
            : 'Answer on your phone. No real names or personal details.';
        let top = this.headerBottom + 34;
        this.platedText(HOST_CENTER_X, top, hint, textStyle('bodyOnArt', {fontSize: '30px', color: COLORS.gold}));
        top += 40;

        if (lastBit) {
            const prompt = this.session.state.data?.assignments?.[0]?.text ?? '';
            const plate = this.platedText(HOST_CENTER_X, 0, prompt, textStyle('title', {
                fontSize: '32px', align: 'center', wordWrap: {width: 1000, useAdvancedWrap: true},
            }), {padX: 28, padY: 14, look: {edge: HEX.gold, edgeAlpha: 1}});
            const h = plate.height + 28;
            plate.setY(top + h / 2);
            top += h + 16;
        }

        // The players along the bottom, and the chat between.
        const rosterY = HOST_HEIGHT - 84;
        this.createRosterRow(rosterY, {size: 72});
        createTvChat(this, {x: 190, y: top, w: 900, h: rosterY - 52 - top}, 'Chat from your phone once your answers are in!');
        // The hurry gag goes over the end of the chat, never over the roster that shows who is still writing.
        this.gagBottom = rosterY - 56;

        this.followProgress();
    }
}
