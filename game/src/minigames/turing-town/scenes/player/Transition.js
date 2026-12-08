import {hubErrorMessage} from '../../../../core/gameHub.js';
import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {COLORS, HEX, readableOn} from '../../../../core/theme.js';
import {createPlatedText} from '../../../../core/ui/Plate.js';
import {createTextButton} from '../../../../core/ui/Button.js';
import {TRANSITIONS} from '../../data/transitions.js';
import {transitionDone} from '../../api.js';
import {buzz as vibrate} from '../../../../core/haptics.js';
import {popIn} from '../../../../core/ui/motion.js';

// The same words as the TV while the announcer explains the next part. The first player can skip.
export class TuringTownPlayerTransition extends PlayerStage {
    constructor() {
        super('TuringTownPlayerTransition');
    }

    build() {
        this.timerText.setVisible(false);
        this.youBeat = null;
        this.title = this.addText('', {fontStyle: '800', align: 'center'}).setColor(COLORS.gold);
        this.captionText = this.addText('', {align: 'center'});
        // Who is on the hot seat (a heading), then their question and the answer under their name (a quote card).
        this.nameText = this.addText('', {align: 'center', fontStyle: '800'});
        this.quoteCard = createPlatedText(this, '', {style: {fontStyle: '700'}, look: {edge: HEX.gold, edgeAlpha: 0.7, alpha: 0.6}});
        this.detailText = this.addText('', {align: 'center', fontStyle: 'italic'}).setColor(COLORS.gold);
        this.skipBtn = createTextButton(this, 0, 0, 'Skip', () => this.skip());
        this.skipBtn.setVisible(!!this.session.you?.leader);
        this.setActions([this.skipBtn]);

        this.listen(this.session, 'state', () => this.showBeat());
        this.showBeat();
    }

    showBeat() {
        const {data, stage} = this.session.state;
        const step = TRANSITIONS[data?.beat];
        if (stage !== 'Transition' || !step) return;
        this.title.setText(step.title);
        this.captionText.setText(step.caption);

        const hot = data.hotSeat;
        this.detailText.setText(hot ? '' : data.hostLine ?? '');
        const you = !!hot && hot.id === this.session.you?.id;
        this.nameText.setText(!hot ? '' : you ? 'It is YOU!' : hot.alias)
            .setColor(hot ? readableOn(hot.color) : COLORS.text);
        // Only on this phone, and once per beat: the hot seat is yours.
        const beat = `${this.session.state.stageSeq}:${data.beat}`;
        if (you && this.youBeat !== beat) {
            this.youBeat = beat;
            popIn(this, this.nameText, {duration: 320});
            vibrate([30, 40, 30]);
        }
        const quote = hot && data.beat === 'answer' ? `${data.topic}\n"${data.answer ?? 'said nothing'}"` : '';
        this.quoteCard.setText(quote).setVisible(!!quote);
        if (this.metrics) this.relayout();
    }

    skip() {
        transitionDone(this.session, this.session.state.data?.beat).catch(err => console.warn(hubErrorMessage(err)));
    }

    layout(m) {
        const {content} = this.frame(m);
        this.fitBlock(this.title, m.type.title + 2, content.w);
        this.fitBlock(this.captionText, m.type.body, content.w);
        this.fitBlock(this.nameText, m.type.title + 4, content.w);
        this.quoteCard.relayout(content.w, m.type.body);
        this.fitBlock(this.detailText, m.type.body, content.w);
        this.stack([this.title, this.captionText, this.nameText, this.quoteCard, this.detailText], content);
    }
}
