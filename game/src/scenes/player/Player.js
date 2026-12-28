import * as Phaser from "phaser";
import {Scene} from "phaser";
import {NetworkManager, serverBase} from "../../core/network.js";
import {enterFullWindow, safeInsets} from "../../core/scaling.js";
import {createTextButton} from "../../core/ui/Button.js";
import {drawPanel} from "../../core/ui/Panel.js";
import {COLORS, textStyle, textResolution} from "../../core/theme.js";
import {measure} from "../../core/stage/playerMetrics.js";
import {visibleArea, watchViewport} from "../../core/viewport.js";
import {forgetLeftSeat, leftSeat, loadCredentials, saveCredentials} from "../../core/session.js";
import {shrinkToFit} from "../../core/ui/textFit.js";
import {beginVisit} from "../../core/stage/visit.js";
import {NAME_MAX, savedName, saveName} from "../../core/playerName.js";

// Bots have no name, so the room must not see one (or a missing one) before the night is over.
const NAME_HINT = 'Your name stays secret until the end of the night.';

// Players can be on a phone or a laptop, so unlike the Host this scene fills the whole window
// (Phaser RESIZE mode) and lays itself out from the real screen size instead of a fixed resolution.
export class Player extends Scene {
    constructor() {
        super("Player");
    }

    create() {
        this.visit = beginVisit(this);
        this.joining = false;
        // A seat this device still holds (a refresh, or a closed tab): rejoin it instead of asking for the code again.
        const saved = loadCredentials();
        if (saved) {
            this.scene.start('PlayerLobby', saved);
            return;
        }

        enterFullWindow(this.scale);

        // Initialize the network manager
        this.network = new NetworkManager({baseUrl: serverBase()});

        this.background = this.add.image(0, 0, 'background');

        // Rounded card the form sits on (redrawn in layout()).
        this.panel = this.add.graphics();

        this.titleText = this.add.text(0, 0, 'Enter Room Code', textStyle('title', {strokeThickness: 0}))
            .setOrigin(0.5)
            .setResolution(textResolution());

        // A real HTML input so phones bring up their keyboard.
        this.codeInput = this.add.dom(0, 0, 'input', {
            textAlign: 'center',
            textTransform: 'uppercase',
            fontFamily: '"Space Mono", Consolas, Menlo, "Courier New", monospace',
            fontWeight: '700',
        });
        const input = this.codeInput.node;
        input.className = 'tt-input';
        input.placeholder = 'AABB-CCDD';
        input.maxLength = 9;
        input.autocomplete = 'off';
        input.autocapitalize = 'characters';
        input.spellcheck = false;
        // Auto-format as the player types: letters/digits only, uppercase, dash after the 4th character.
        input.addEventListener('input', () => {
            const raw = input.value.replace(/[^a-z0-9]/gi, '').toUpperCase().slice(0, 8);
            input.value = raw.length > 4 ? `${raw.slice(0, 4)}-${raw.slice(4)}` : raw;
        });
        input.addEventListener('keydown', (e) => {
            if (e.key === 'Enter') this.join();
        });

        // Optional. After the code in the page, so a phone's Next key goes from one to the other.
        this.nameInput = this.add.dom(0, 0, 'input', {textAlign: 'center'});
        const name = this.nameInput.node;
        name.className = 'tt-input';
        name.placeholder = 'Name (optional)';
        name.setAttribute('aria-label', 'Your name (optional)');
        name.maxLength = NAME_MAX;
        name.autocomplete = 'off';
        name.spellcheck = false;
        name.value = savedName();
        name.addEventListener('keydown', (e) => {
            if (e.key === 'Enter') this.join();
        });

        this.statusText = this.add.text(0, 0, NAME_HINT, textStyle('body', {color: COLORS.text, align: 'center', wordWrap: {width: 300, useAdvancedWrap: true}}))
            .setOrigin(0.5)
            .setResolution(textResolution());

        this.joinBtn = createTextButton(this, 0, 0, 'Join', () => this.join(), {variant: 'primary'});
        this.quitBtn = createTextButton(this, 0, 0, 'Back', () => this.quit(), {variant: 'ghost'});

        this.input.keyboard.on('keydown-ESC', () => this.quit());

        // Quit a game that is still on: offer that room, whose seat is still there.
        const left = leftSeat();
        if (left) {
            input.value = left.roomCode;
            this.statusText.setText('Your game is still on. Tap Join to go back in.');
        }

        this.layout();
        this.scale.on('resize', this.layout, this);
        const unwatch = watchViewport(() => this.layout());
        this.events.once('shutdown', () => {
            this.scale.off('resize', this.layout, this);
            unwatch();
        });
    }

    /** Position and size everything from the current window size (and what the keyboard leaves visible). */
    layout() {
        if (this.sys.settings.status >= Phaser.Scenes.SHUTDOWN) return;
        const {width, height} = this.scale;
        const view = visibleArea(height);
        const m = measure({width, height: view.keyboard > 0 ? view.height : height, top: view.keyboard > 0 ? view.top : 0, safe: safeInsets()});
        const gap = m.space.lg;

        // Background covers the whole window (cropping rather than letterboxing).
        this.background.setPosition(width / 2, height / 2)
            .setScale(Math.max(width / this.background.width, height / this.background.height));

        // A compact form, centred: it never needs to be wider than a code and a button.
        const w = Math.min(m.panelW - 2 * m.pad, 420);
        shrinkToFit(this.titleText, w, m.type.title + 4, 18);
        this.statusText.setFontSize(m.type.body).setWordWrapWidth(w, true);
        const inputH = Math.max(m.button.height, Math.round(60 * m.u));
        const statusH = this.statusText.text ? this.statusText.height + gap : 0;
        // On a short screen (the keyboard is up, a phone on its side) the two boxes share a row.
        const row = m.compact;
        const inputW = row ? (w - m.space.md) / 2 : w;
        const inputsH = row ? inputH : 2 * inputH + m.space.md;
        const contentH = this.titleText.height + gap + inputsH + gap + statusH + m.button.height * 2 + m.space.md;
        const cardW = w + 2 * m.pad;
        const cardH = Math.min(m.panelH, contentH + 2 * m.pad + m.space.md);
        const top = m.cy - cardH / 2;
        drawPanel(this.panel, m.cx - cardW / 2, top, cardW, cardH, m.u);

        let y = top + m.pad + m.space.sm;
        this.titleText.setPosition(m.cx, y + this.titleText.height / 2);
        y += this.titleText.height + gap;
        for (const {node} of [this.codeInput, this.nameInput]) {
            node.style.width = `${inputW}px`;
            node.style.height = `${inputH}px`;
        }
        this.codeInput.node.style.fontSize = `${row ? 20 : Math.max(20, Math.round(30 * m.u))}px`;
        this.nameInput.node.style.fontSize = `${row ? 16 : Math.max(18, Math.round(22 * m.u))}px`;
        // Placed by its top-left corner: Phaser's cached size (used to centre an element) can lag behind the CSS.
        this.codeInput.updateSize();
        this.codeInput.setOrigin(0, 0).setPosition(m.cx - w / 2, y);
        this.nameInput.updateSize();
        this.nameInput.setOrigin(0, 0).setPosition(row ? m.cx + w / 2 - inputW : m.cx - w / 2, row ? y : y + inputH + m.space.md);
        y += inputsH + gap;
        if (statusH) {
            this.statusText.setPosition(m.cx, y + this.statusText.height / 2);
            y += statusH;
        }
        this.joinBtn.resize(w, m.button.height, m.type.button + 2).setPosition(m.cx, y + m.button.height / 2);
        y += m.button.height + m.space.md;
        this.quitBtn.resize(w, m.button.height, m.type.button).setPosition(m.cx, y + m.button.height / 2);
    }

    setStatus(text) {
        this.statusText.setText(text);
        this.layout();
    }

    /** The refused box shakes once and its edge turns pink (style.css, .tt-refused) until it is edited. */
    showRefused(input = this.codeInput.node) {
        input.classList.remove('tt-refused');
        // Read the layout so the browser restarts the animation when the class comes back.
        void input.offsetWidth;
        input.classList.add('tt-refused');
        input.addEventListener('input', () => input.classList.remove('tt-refused'), {once: true});
    }

    /** Leave the join screen and go back to the main menu. */
    quit() {
        this.scene.start('MainMenu');
    }

    async join() {
        const roomCode = this.codeInput.node.value.trim().toUpperCase();
        const name = this.nameInput.node.value.trim();
        if (!roomCode || this.joining) return;

        this.joining = true;
        this.setStatus('Joining...');
        const visit = this.visit;

        try {
            const joined = await this.network.post('/api/room/join', {roomCode, name});
            // Went Back before the answer came: do not keep the seat (the server frees it when nobody connects).
            if (!visit.live) return;

            // Joined: hand off to the waiting screen, which opens the real-time connection.
            const credentials = {
                roomCode: joined.roomCode,
                playerId: joined.playerId,
                playerToken: joined.playerToken,
            };
            saveCredentials(credentials);
            saveName(name);
            this.scene.start('PlayerLobby', credentials);
        } catch (err) {
            if (!visit.live) return;
            // The game has started: if this device quit it, the seat is still there, so go back into it.
            const left = err.data?.code === 'game_started' ? leftSeat(roomCode) : null;
            if (left) {
                saveCredentials(left);
                this.scene.start('PlayerLobby', left);
                return;
            }
            // The room of a game this device quit is gone (the TV closed it): stop offering it.
            if (err.data?.code === 'room_not_found' && leftSeat(roomCode)) {
                forgetLeftSeat(roomCode);
                this.setStatus('That game has ended.');
                return;
            }
            this.setStatus(err.message);
            this.showRefused(err.data?.code === 'invalid_name' ? this.nameInput.node : undefined);
        } finally {
            if (visit.live) this.joining = false;
        }
    }

}
