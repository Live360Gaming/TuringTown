import {HOST_CENTER_X, HOST_HEIGHT, HOST_WIDTH} from '../../../../constants.js';
import {createAvatar} from '../../../../core/characters.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {COLORS, HEX, readableOn, textStyle} from '../../../../core/theme.js';
import {createPlatedText} from '../../../../core/ui/Plate.js';
import {popIn} from '../../../../core/ui/motion.js';
import {TutorialPlayer} from '../../../../core/tutorial/TutorialPlayer.js';
import {createTextButton} from '../../../../core/ui/Button.js';
import {TRANSITIONS} from '../../data/transitions.js';
import {transitionDone} from '../../api.js';

// The announcer explains the next part. The TV plays the line, then tells the server to move on.
export class TuringTownHostTransition extends HostStage {
    constructor() {
        super('TuringTownHostTransition');
    }

    build() {
        this.timerText.setVisible(false);
        this.beat = null;
        this.player = null;
        this.extras = [];

        createTextButton(this, HOST_WIDTH - 112, HOST_HEIGHT - 40, 'Skip', () => this.player?.finish(), {width: 180, height: 50, fontSize: '22px'});

        // Two transitions can follow each other without a scene change, so each new beat is drawn from the state.
        this.listen(this.session, 'state', () => this.showBeat());
        this.events.once('shutdown', () => this.player?.destroy());
        this.showBeat();
    }

    showBeat() {
        const {data, stage} = this.session.state;
        if (stage !== 'Transition' || data?.beat === this.beat) return;
        const step = TRANSITIONS[data.beat];
        if (!step) return;
        this.beat = data.beat;

        this.player?.dispose();
        this.extras.forEach(item => item.destroy());
        this.extras = [];

        this.setTitle(step.title);
        this.setInstruction(data.hostLine ?? '');
        this.instructionText.setColor(COLORS.gold).setFontStyle('italic');

        const hasCard = !!data.hotSeat;
        const beat = data.beat;
        this.player = new TutorialPlayer(this, [{
            id: beat, type: 'animation', animation: hasCard ? 'blank' : step.animation, narration: beat,
            caption: step.caption, durationMs: step.durationMs,
        }], {
            onDone: () => transitionDone(this.session, beat).catch(err => console.warn(hubErrorMessage(err))),
        });
        this.player.dots.forEach(dot => dot.setVisible(false));
        this.player.start(0);

        if (hasCard) this.showHotSeat(data);
    }

    showHotSeat({hotSeat, topic, answer, beat}) {
        const top = this.headerBottom + 14;
        // The hot seat pops up: the same for whoever sits there.
        const avatar = createAvatar(this, HOST_CENTER_X, top + 85, 170, hotSeat);
        this.extras.push(avatar);
        popIn(this, avatar, {duration: 320});
        this.extras.push(this.platedText(HOST_CENTER_X, top + 196, hotSeat.alias,
            textStyle('title', {fontSize: '34px', color: readableOn(hotSeat.color, COLORS.bgDeep)}), {padX: 22, padY: 6}));
        if (beat !== 'answer') return;
        // The question, then the answer under their name, as a quote card.
        const quote = createPlatedText(this, `${topic}\n"${answer ?? 'said nothing'}"`, {
            role: 'instruction', style: {fontSize: '30px'}, look: {edge: HEX.gold, edgeAlpha: 0.8, alpha: 0.9}, pad: 16, fitWidth: true,
        }).relayout(1000);
        // A long answer shrinks rather than run into the caption under it.
        const room = (this.player?.wordsTop ?? HOST_HEIGHT) - 12 - (top + 236);
        for (let size = 30; quote.layoutHeight > room && size > 20; ) quote.relayout(1000, size -= 2);
        quote.setPosition(HOST_CENTER_X, top + 236 + quote.layoutHeight / 2);
        this.extras.push(quote);
    }
}
