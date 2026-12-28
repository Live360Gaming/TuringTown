import {Scene} from 'phaser';
import {HOST_CENTER_X, HOST_CENTER_Y, HOST_HEIGHT, HOST_WIDTH} from '../../../constants.js';
import {createTextButton, PANEL} from '../../../core/ui/Button.js';
import {hubErrorMessage} from '../../../core/gameHub.js';
import {getSession} from '../../../core/session.js';
import {openOverlay} from '../../../core/stage/overlay.js';
import {COLORS, HEX, textStyle} from '../../../core/theme.js';

/**
 * The TV while the game is paused (core/pause.js runs and stops it with the server's state). Resume or ESC goes on, for
 * everyone; Quit asks first.
 */
export class Paused extends Scene {
    constructor() {
        super('Paused');
    }

    create() {
        const cx = HOST_CENTER_X;
        const cy = HOST_CENTER_Y;
        // Dark enough that nobody can study the answers with the clock stopped.
        this.add.rectangle(cx, cy, HOST_WIDTH, HOST_HEIGHT, 0x000000, 0.95).setInteractive();
        this.add.rectangle(cx, cy, 600, 300, PANEL).setStrokeStyle(3, HEX.cyan);
        this.add.text(cx, cy - 86, 'Paused', textStyle('title', {fontSize: '56px'})).setOrigin(0.5);
        this.status = this.add.text(cx, cy - 22, 'Everyone\'s phone is paused too.', textStyle('instruction', {fontSize: '24px'})).setOrigin(0.5);
        this.quitBtn = createTextButton(this, cx - 140, cy + 70, 'Quit', () => openOverlay(this, 'QuitConfirm', {inGame: true}), {width: 220, height: 64, fontSize: '28px'});
        this.resumeBtn = createTextButton(this, cx + 140, cy + 70, 'Resume', () => this.resumeGame(), {width: 220, height: 64, fontSize: '28px', variant: 'primary'});
        // Not a held key: the press that paused the game must not resume it.
        this.input.keyboard.on('keydown-ESC', event => event.repeat || this.resumeGame());
    }

    async resumeGame() {
        try {
            await getSession(this)?.setPaused(false);
        } catch (err) {
            if (this.sys.isActive()) this.status.setText(hubErrorMessage(err)).setColor(COLORS.danger);
        }
    }
}
