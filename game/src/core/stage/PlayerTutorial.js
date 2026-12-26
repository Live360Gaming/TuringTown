import {PlayerStage} from './PlayerStage.js';
import {hubErrorMessage} from '../gameHub.js';
import {createTextButton} from '../ui/Button.js';
import {COLORS} from '../theme.js';

/**
 * A game's how-to-play on the phone. The tutorial plays on the TV; the phone points there and shows the current
 * step's title and its `phone` line (or its caption). The leader (the first player to join) can skip it for everyone; the others are told so.
 * Each game subclasses this with its scene key and its tutorial steps.
 */
export class PlayerTutorial extends PlayerStage {
    constructor(key, steps) {
        super(key);
        this.steps = steps;
    }

    build() {
        this.timerText.setVisible(false);
        this.title = this.addText('Watch the TV', {fontStyle: '800'});
        this.stepTitle = this.addText('', {fontStyle: '800', align: 'center'}).setColor(COLORS.gold);
        this.captionText = this.addText('', {align: 'center'});
        this.skipHint = this.addText('The first player can skip this.', {align: 'center'}).setColor(COLORS.textMuted);
        this.errorText = this.addText('', {align: 'center'}).setColor(COLORS.danger);
        this.skipBtn = createTextButton(this, 0, 0, 'Skip intro', () => this.skip(), {variant: 'primary'});
        this.setActions([this.skipBtn]);

        // The host reports each step it shows, and the server passes it on in the state.
        this.listen(this.session, 'state', () => this.showStep());
        this.listen(this.session, 'roster', () => this.showLeader());
        this.showStep();
        this.showLeader();
    }

    showStep() {
        const step = this.steps[this.session.state.step];
        this.stepTitle.setText(step?.title ?? '');
        this.captionText.setText(step?.phone ?? step?.caption ?? '');
        if (this.metrics) this.relayout();
    }

    showLeader() {
        const leader = !!this.session.you?.leader;
        this.skipBtn.setVisible(leader);
        this.skipHint.setVisible(!leader);
        if (this.metrics) this.relayout();
    }

    skip() {
        this.skipBtn.setEnabled(false);
        this.errorText.setText('');
        const visit = this.visit;
        this.session.invoke('TutorialDone').catch(err => {
            if (!this.isCurrent(visit)) return;
            this.skipBtn.setEnabled(true);
            this.errorText.setText(hubErrorMessage(err));
            this.relayout();
        });
    }

    layout(m) {
        const {content} = this.frame(m);
        this.fitBlock(this.title, m.type.title + 6, content.w);
        this.fitBlock(this.stepTitle, m.type.heading, content.w);
        this.fitBlock(this.captionText, m.type.body, content.w);
        this.fitBlock(this.skipHint, m.type.small, content.w);
        this.fitBlock(this.errorText, m.type.small, content.w);
        this.stack([this.title, this.stepTitle, this.captionText, this.skipHint, this.errorText], content);
    }
}
