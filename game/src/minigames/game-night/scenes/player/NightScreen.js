import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {createTextButton} from '../../../../core/ui/Button.js';
import {COLORS} from '../../../../core/theme.js';

/**
 * A simple phone screen for the night's own stages: a title, a few lines, and (for the leader only, when
 * `continueLabel` is set) a button that moves the night on. Subclasses implement `lines()`, which returns
 * {title, body, detail} from the state, and may set `continueLabel`.
 */
export class NightScreen extends PlayerStage {
    build() {
        this.titleText = this.addText('', {fontStyle: '800', align: 'center'});
        this.bodyText = this.addText('', {align: 'center'});
        this.detailText = this.addText('', {align: 'center'}).setColor(COLORS.gold);
        this.errorText = this.addText('', {align: 'center'}).setColor(COLORS.danger);
        this.stageSeq = this.session.state.stageSeq;

        this.continueBtn = createTextButton(this, 0, 0, this.continueLabel ?? 'Continue', () => this.continue(), {variant: 'primary'});
        this.setActions([this.continueBtn]);

        this.listen(this.session, 'state', () => this.show());
        this.listen(this.session, 'roster', () => this.show());
        this.show();
    }

    /** {title, body, detail} for the current state. */
    lines() {
        return {title: '', body: '', detail: ''};
    }

    show() {
        const {title = '', body = '', detail = ''} = this.lines(this.session.state.data ?? {});
        this.titleText.setText(title);
        this.bodyText.setText(body);
        this.detailText.setText(detail);
        this.continueBtn.setVisible(!!this.continueLabel && !!this.session.you?.leader);
        if (this.metrics) this.relayout();
    }

    continue() {
        this.continueBtn.setEnabled(false);
        this.errorText.setText('');
        // The screen this press was made on: the server ignores it once the night has moved past it.
        const visit = this.visit;
        this.session.invoke('ContinueNight', this.stageSeq).catch(err => {
            if (!this.isCurrent(visit)) return;
            this.continueBtn.setEnabled(true);
            this.errorText.setText(hubErrorMessage(err));
            this.relayout();
        });
    }

    /** The player's own points so far, from a list of standings. */
    myPoints(standings = []) {
        const mine = standings.findIndex(s => s.playerId === this.session.you?.id);
        return mine < 0 ? null : {rank: mine + 1, points: standings[mine].points, of: standings.length};
    }

    /** The texts this screen stacks, top to bottom. Subclasses may add their own. */
    blocks() {
        return [this.titleText, this.bodyText, this.detailText, this.errorText];
    }

    layout(m) {
        const {content} = this.frame(m);
        this.fitBlock(this.titleText, m.type.title + 4, content.w);
        this.fitBlock(this.bodyText, m.type.heading, content.w);
        this.fitBlock(this.detailText, m.type.body, content.w);
        this.fitBlock(this.errorText, m.type.small, content.w);
        this.stack(this.blocks(), content);
    }
}
