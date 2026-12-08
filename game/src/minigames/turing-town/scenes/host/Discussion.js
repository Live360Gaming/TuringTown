import {HostStage} from '../../../../core/stage/HostStage.js';
import {HOST_CENTER_X} from '../../../../constants.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';
import {createPlatedText} from '../../../../core/ui/Plate.js';
import {chatHint, hotSeatCard, meterLine, roundTitle} from '../../rounds.js';
import {createTable} from './table.js';

// The anonymous chat on the TV: everyone around a table in a random order, each message in a bubble above
// whoever said it. Players only ever appear as their alias and character. Form answers stay private, so none are shown.
export class TuringTownHostDiscussion extends HostStage {
    constructor() {
        super('TuringTownHostDiscussion');
    }

    build() {
        const {data} = this.session.state;
        // The hot seat chat and the final chat follow each other on this same screen, so a new round redraws it.
        const round = this.session.state.round;
        this.listen(this.session, 'state', state => {
            if (state.stage === 'Discussion' && state.round !== round) this.scene.restart();
        });
        this.setTitle(roundTitle(this.session.state));
        this.setInstruction(chatHint(data));
        if (data?.kind === 'Final') this.speak('discussion', data.hostLine);

        // The hot seat's question and the answer under their name, on a card under the header.
        let ceiling = this.headerBottom + 10;
        const card = hotSeatCard(data);
        if (card) {
            const plated = createPlatedText(this, card, {
                role: 'instruction', style: {fontSize: '22px'}, look: {edge: HEX.gold, edgeAlpha: 0.8, alpha: 0.9}, pad: 12, fitWidth: true,
            }).relayout(1000);
            plated.setPosition(HOST_CENTER_X, ceiling + plated.layoutHeight / 2);
            ceiling += plated.layoutHeight + 8;
        }

        // Who the room suspects so far: a small chip, bottom left on the hot seat (the card has the top), under the
        // header in the final.
        const meter = meterLine(data?.meter);
        if (meter) {
            const style = textStyle('meta', {fontSize: '18px', color: COLORS.cyan});
            if (card) this.platedText(0, 0, meter, style, {padX: 12, padY: 6}).setOrigin(0, 0.5).setPosition(60, 700).setDepth(4);
            else {
                this.platedText(HOST_CENTER_X, ceiling + 14, meter, style, {padX: 12, padY: 6});
                ceiling += 36;
            }
        }

        const table = createTable(this, {drift: true, ceiling: () => ceiling});
        table.showRecent(this.session.transcript);
        this.listen(this.session, 'transcript', transcript => table.showRecent(transcript));

        // A soft pop on the TV for every new line.
        this.listen(this.session, 'chat', () => this.sound.play('message_sfx2'));
    }
}
