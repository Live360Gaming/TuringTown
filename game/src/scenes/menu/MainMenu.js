import {Scene} from 'phaser'
import {enterFullWindow, fitImageToScreen} from "../../core/scaling.js";
import {createMenuButton} from "../../core/ui/MenuButton.js";
import {MENU_NOTICE_KEY} from "../../core/session.js";
import {HEX} from '../../core/theme.js';

export class MainMenu extends Scene {
    constructor() {
        super('MainMenu');
    }

    create() {
        // The menu fills the whole window (Host switches to a fixed 16:9 size when it starts).
        enterFullWindow(this.scale);

        fitImageToScreen(this, 'background');

        // The art gives the frame and icon; the words are live text, sized for this screen (see core/ui/MenuButton.js).
        this.hostBtn = createMenuButton(this, 'start_tv_btn', {title: 'TV', subtitle: 'START HOST CLIENT (TV SCREEN)', short: 'TV SCREEN', accent: HEX.green},
            () => this.scene.start('Host'));
        this.playerBtn = createMenuButton(this, 'join_phone_btn', {title: 'JOIN', subtitle: 'JOIN A GAME (MOBILE CONTROLLER)', short: 'MOBILE CONTROLLER', accent: 0xffa630},
            () => this.scene.start('Player'));

        // One-time message, e.g. the goodbye when the host closed the room.
        const notice = this.game.registry.get(MENU_NOTICE_KEY);
        this.game.registry.remove(MENU_NOTICE_KEY);
        this.notice = notice
            ? this.add.text(0, 0, notice, {fontSize: '24px', color: '#ffffff', align: 'center', backgroundColor: '#000000cc', padding: {x: 16, y: 12}}).setOrigin(0.5, 0)
            : null;

        this.layout();
        this.scale.on('resize', this.layout, this);
        this.events.once('shutdown', () => this.scale.off('resize', this.layout, this));
    }

    /** Center the buttons in the current window size. */
    layout() {
        const {width, height} = this.scale;
        const buttonHeight = 170;
        const gap = 16;
        // As wide as a phone allows, never taller than the screen, and a little bigger on a big screen.
        const most = Math.max(1.15, Math.min(1.5, width / 1300));
        const scale = Math.min(most, (width - 32) / 432, (height - 48) / (2 * buttonHeight + gap));

        const half = (buttonHeight * scale + gap) / 2;
        this.hostBtn.resize(432 * scale).setPosition(width / 2, height / 2 - half);
        this.playerBtn.resize(432 * scale).setPosition(width / 2, height / 2 + half);
        this.notice?.setPosition(width / 2, 16).setWordWrapWidth(width - 32);
    }
}
