import {hubErrorMessage} from '../gameHub.js';
import {createTextButton} from './Button.js';
import {COLORS, textStyle} from '../theme.js';

/**
 * The button that moves the night on (past a game's results, the scoreboard, or the finale). Only the host and the
 * leader (the first player to join) may press it; the server checks. The press names the screen it was made on
 * (`stageSeq`), so a late or repeated press never moves the night on twice. Returns {button, status}.
 */
export function addContinueButton(scene, x, y, label, {width = 300, height = 64, fontSize = '28px', variant = 'primary'} = {}) {
    const status = scene.add.text(x, y + height / 2 + 16, '', textStyle('bodyOnArt', {fontSize: '20px', color: COLORS.danger})).setOrigin(0.5);
    const stageSeq = scene.session.state.stageSeq;
    const button = createTextButton(scene, x, y, label, () => {
        button.setEnabled(false);
        status.setText('');
        pressContinue(scene, stageSeq, message => {
            button.setEnabled(true);
            status.setText(message);
        });
    }, {width, height, fontSize, variant});
    return {button, status};
}

/**
 * Asks the server to move the night on from the screen `stageSeq` names (it ignores a press once the night has moved
 * past it). On a refusal, while that screen still shows, `onRefused(message)` gets the server's words. A TV screen or a
 * phone screen (anything with `session`, `visit` and `isCurrent`).
 */
export function pressContinue(scene, stageSeq, onRefused) {
    const visit = scene.visit;
    scene.session.invoke('ContinueNight', stageSeq).catch(err => {
        if (scene.isCurrent(visit)) onRefused(hubErrorMessage(err));
    });
}
