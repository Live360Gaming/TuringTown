import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {createTextButton} from '../../../../core/ui/Button.js';
import {COLORS} from '../../../../core/theme.js';

// The end of the game, on the phone. The host, or the leader (the first player), decides when the night moves on.
export class TuringTownPlayerResults extends PlayerStage {
    constructor() {
        super('TuringTownPlayerResults');
    }

    build() {
        this.timerText.setVisible(false);

        const {winner, hotSeatWasTheirs, roles = []} = this.session.state.data ?? {};
        const humansWon = winner === 'Humans';
        const imposter = roles.find(r => r.imposter);
        this.title = this.addText(humansWon ? 'The humans win!' : 'The bots win!', {fontStyle: '800', align: 'center'});
        this.subText = this.addText([humansWon ? 'A bot was caught.' : 'The bots blended in perfectly.',
            hotSeatWasTheirs === true ? 'The hot seat answer really was theirs.' : hotSeatWasTheirs === false ? 'Somebody else wrote the hot seat answer.' : '',
            imposter?.playerId === this.session.you?.id ? 'You were the Imposter! Your bonus shows on the scoreboard.'
                : imposter ? `${imposter.alias} was the Imposter.` : '',
        ].filter(Boolean).join('\n'), {align: 'center'});
        this.hintText = this.addText('Look at the TV to see who was who.', {align: 'center'}).setColor(COLORS.textMuted);

        // Only the leader (the first player to join) can move the night on to the next game.
        this.errorText = this.addText('', {align: 'center'}).setColor(COLORS.danger);
        this.againBtn = createTextButton(this, 0, 0, 'Continue', () => this.playAgain(), {variant: 'primary'});
        this.againBtn.setVisible(!!this.session.you?.leader);
        this.stageSeq = this.session.state.stageSeq;
        this.setActions([this.againBtn]);
    }

    playAgain() {
        // The press names this screen, so a second tap or a late one never moves the night on twice.
        const visit = this.visit;
        this.againBtn.setEnabled(false);
        this.errorText.setText('');
        this.session.invoke('ContinueNight', this.stageSeq).catch(err => {
            if (!this.isCurrent(visit)) return;
            this.againBtn.setEnabled(true);
            this.errorText.setText(hubErrorMessage(err));
            this.relayout();
        });
    }

    layout(m) {
        const {content} = this.frame(m);
        this.fitBlock(this.title, m.type.title + 6, content.w);
        this.fitBlock(this.subText, m.type.body, content.w);
        this.fitBlock(this.hintText, m.type.small + 1, content.w);
        this.fitBlock(this.errorText, m.type.small, content.w);
        this.stack([this.title, this.subText, this.hintText, this.errorText], content);
    }
}
