import {Scene} from "phaser";
import {HOST_CENTER_X, HOST_CENTER_Y, HOST_HEIGHT, HOST_WIDTH} from "../../../constants.js";
import {createTextButton, PANEL} from "../../../core/ui/Button.js";
import {leaveToMenu} from "../../../core/session.js";
import {HEX} from '../../../core/theme.js';

/**
 * "Would you like to quit?", on top of any TV screen (core/stage/overlay.js). ESC or Cancel closes it; Quit closes the
 * room for everyone. During a game (`data.inGame`) it says so, since one key press would otherwise end the night.
 */
export class QuitConfirm extends Scene {
    constructor() {
        super("QuitConfirm");
    }

    create(data) {
        const cx = HOST_CENTER_X;
        const cy = HOST_CENTER_Y;
        this.add.rectangle(cx, cy, HOST_WIDTH, HOST_HEIGHT, 0x000000, 0.6).setInteractive();
        this.add.rectangle(cx, cy, 560, 260, PANEL).setStrokeStyle(3, HEX.cyan);
        this.add.text(cx, cy - 55, 'Would you like to quit?', {fontSize: '36px', color: '#ffffff'}).setOrigin(0.5);
        if (data?.inGame) this.add.text(cx, cy - 10, 'This ends the game for everyone.', {fontSize: '22px', color: '#ffffff'}).setOrigin(0.5);
        this.cancelBtn = createTextButton(this, cx - 130, cy + 55, 'Cancel', () => this.scene.stop(), {width: 200, height: 60, fontSize: '26px'});
        this.quitBtn = createTextButton(this, cx + 130, cy + 55, 'Quit', () => leaveToMenu(this), {width: 200, height: 60, fontSize: '26px'});

        // Listeners on this scene's keyboard are removed automatically when the scene stops.
        this.input.keyboard.on('keydown-ESC', () => this.scene.stop());
    }
}
