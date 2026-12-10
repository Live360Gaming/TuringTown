import * as Phaser from "phaser";
import {Scene} from "phaser";
import {enterFullWindow, safeInsets} from "../../core/scaling.js";
import {createTextButton} from "../../core/ui/Button.js";
import {drawPanel} from "../../core/ui/Panel.js";
import {COLORS, HEX, readableOn, textStyle} from "../../core/theme.js";
import {measure, MIN_TOUCH} from "../../core/stage/playerMetrics.js";
import {hubErrorMessage} from "../../core/gameHub.js";
import {createAvatar} from "../../core/characters.js";
import {CHARACTER_KEYS} from "../../constants.js";
import {lineupLine, saboteurLine} from "../../core/lineup.js";
import {GameSession, getSession, leaveToMenu, setSession} from "../../core/session.js";
import {listen} from "../../core/stage/listen.js";
import {beginVisit} from "../../core/stage/visit.js";
import * as motion from "../../core/ui/motion.js";
import {buzz as vibrate} from "../../core/haptics.js";

// Waiting screen: the player has joined and sees the alias and character the server gave them until the host
// starts the game. It also keeps the GameSession for the whole visit; after a game ends the director brings the
// player back here and the same session is reused (see core/director.js).
const PICK_SIZE = 76;
// A tap that moves less than this is a pick; more is a drag of the picker strip.
const DRAG_SLOP = 8;

export class PlayerLobby extends Scene {
    constructor() {
        super("PlayerLobby");
    }

    init(data) {
        // From the Player (join) scene or the Preloader: {roomCode, playerId, playerToken}. Empty when the director
        // returns us here (it always starts scenes with fresh data).
        this.joinData = data?.roomCode ? data : null;
    }

    create() {
        enterFullWindow(this.scale);
        // This visit's token: a reply that arrives after the player left (or after a later visit began) touches nothing.
        this.visit = beginVisit(this);

        this.background = this.add.image(0, 0, 'background');
        this.panel = this.add.graphics();
        this.avatar = null;
        // The face and the ready state this visit last showed: a new pick pops in and getting ready pulses (every
        // roster push redraws the avatar, so the change is found here); the first drawing does neither.
        this.shownCharacter = null;
        this.shownReady = null;
        this.pickerTiles = [];
        this.picker = {mode: 'grid', scroll: 0, maxScroll: 0, cell: 0, view: null, drag: null, centred: false};
        // The tiles live in one container so the strip can scroll and be clipped; a single zone over the picker
        // takes the taps and drags, so a tile hidden behind the clip can never be picked.
        this.pickerStrip = this.add.container(0, 0);
        this.pickerClip = this.make.graphics({}, false);
        this.pickerZone = this.add.zone(0, 0, 1, 1).setOrigin(0, 0).setInteractive({useHandCursor: true});
        this.pickerZone.on('pointerdown', this.pickerDown, this);
        this.input.on('pointermove', this.pickerMove, this);
        this.input.on('pointerup', this.pickerUp, this);
        this.input.on('wheel', this.pickerWheel, this);
        this.pickerPrev = createTextButton(this, 0, 0, '‹', () => this.scrollPicker(-1), {width: MIN_TOUCH, height: 70, fontSize: '40px', variant: 'ghost'});
        this.pickerNext = createTextButton(this, 0, 0, '›', () => this.scrollPicker(1), {width: MIN_TOUCH, height: 70, fontSize: '40px', variant: 'ghost'});
        this.pickerPrev.setVisible(false);
        this.pickerNext.setVisible(false);
        this.nameText = this.add.text(0, 0, '', textStyle('title', {color: COLORS.text, strokeThickness: 0})).setOrigin(0.5).setResolution(window.devicePixelRatio);
        this.titleText = this.add.text(0, 0, '', textStyle('meta', {color: COLORS.cyan})).setOrigin(0.5).setResolution(window.devicePixelRatio);
        this.statusText = this.add.text(0, 0, 'Connecting...', textStyle('body', {color: COLORS.text, align: 'center'})).setOrigin(0.5).setResolution(window.devicePixelRatio);
        this.readyBtn = createTextButton(this, 0, 0, "I'm ready", () => this.toggleReady(), {variant: 'primary'});
        // Only the first player to join (the leader) sees this one.
        this.startBtn = createTextButton(this, 0, 0, 'Start Game', () => this.startGame());
        this.startBtn.setVisible(false);
        this.minPlayers = 1;
        this.quitBtn = createTextButton(this, 0, 0, 'Quit', () => this.quit(), {variant: 'ghost'});

        this.input.keyboard.on('keydown-ESC', () => this.quit());

        this.layout();
        this.scale.on('resize', this.layout, this);
        this.events.once('shutdown', () => this.cleanup());

        this.connect();
    }

    async connect() {
        const visit = this.visit;
        let session = getSession(this);

        // A live session for this very seat is kept, never replaced by a second connection.
        const sameSeat = session && !session.closed && session.role === 'player' && this.joinData
            && session.playerId === this.joinData.playerId && session.roomCode === this.joinData.roomCode;
        if (this.joinData && !sameSeat) {
            const {roomCode, playerId, playerToken} = this.joinData;
            session = new GameSession(this.game, {role: 'player', roomCode, playerId, playerToken, lobbyKey: 'PlayerLobby'});
            setSession(this.game, session);
        } else if (session?.role !== 'player') {
            this.scene.start('MainMenu');
            return;
        }

        this.session = session;
        // Removed when this visit ends, even if the connection is still being made.
        listen(this, session, 'roster', this.show);
        listen(this, session, 'room', this.applyRoom);
        listen(this, session, 'gameError', this.showGameError);
        listen(this, session, 'link', this.showLink);
        // Retries until it works; it fails only when the seat is gone for good, and the session then takes the player
        // back to the menu with a note (and forgets the seat) by itself.
        if (!await session.open() || !visit.live) return;
        if (!session.joined) {
            this.showLink(session.link);
            return;
        }
        this.applyRoom(this.session.room);
        // A refresh, or a return after a game, may already be past the lobby; the director has moved us on if so.
        this.show();
    }

    /** While the connection is down the buttons would only fail; the banner at the top says why. */
    showLink(link) {
        if (link === 'reconnecting') this.setStatus('Reconnecting...');
        else if (link === 'online') {
            this.applyRoom(this.session.room);
            this.show();
        }
    }

    /** Shows who this player is and what is happening. */
    show() {
        const you = this.session.you;
        // The director may already have moved us on to a game screen.
        if (!you || !this.visit.live || !this.scene.isActive()) return;

        this.avatar?.destroy();
        this.avatar = createAvatar(this, 0, 0, 200, you);
        this.nameText.setText(you.alias).setColor(readableOn(you.color));
        this.titleText.setText(`You're in ${this.session.roomCode}`);
        this.refreshPicker();
        this.updateReady();
        this.layout();
        if (this.shownCharacter && this.shownCharacter !== you.characterId) motion.popIn(this, this.avatar);
        else if (this.shownReady === false && you.ready) motion.pulse(this, this.avatar, {scale: 1.08, duration: 180});
        this.shownCharacter = you.characterId;
        this.shownReady = !!you.ready;
    }

    /** The room's limits, pushed by the server: the leader's Start button needs the minimum number of players. */
    applyRoom(room) {
        if (!room || !this.visit.live) return;
        this.minPlayers = room.minPlayers ?? 1;
        // What the host picked to play (the AI's order, the host's order or one game), and whether a saboteur may be
        // among them, shown under the status line.
        this.lineup = [lineupLine(room), saboteurLine(room)].filter(Boolean).join('\n');
        this.updateReady();
    }

    /** The Ready toggle, the leader's Start button, and the line telling everyone what we are waiting for. */
    updateReady() {
        const you = this.session?.you;
        if (!you || !this.visit.live) return;

        const roster = this.session.roster;
        const waiting = roster.filter(p => !p.ready).length;
        const all = roster.length > 0 && waiting === 0;
        const enough = roster.length >= this.minPlayers;

        // Ready is a switch: pink while you still need to tap it, green once you have (tap again to undo).
        this.readyBtn.setVariant(you.ready ? 'on' : 'primary').setLabel(you.ready ? '✓ Ready (undo)' : "I'm ready");
        const leaderChanged = this.startBtn.visible !== !!you.leader;
        this.startBtn.setVisible(!!you.leader);
        this.startBtn.setEnabled(all && enough);

        let text;
        if (!enough) text = `Waiting for more players (${roster.length}/${this.minPlayers})...`;
        else if (all) text = you.leader ? 'Everyone is ready. Start when you like!' : 'Everyone is ready. Waiting for the host to start...';
        else text = `Waiting for ${waiting} ${waiting === 1 ? 'player' : 'players'} to get ready...`;
        // Why the last start failed goes above the waiting line, which still says what the lobby waits for.
        this.setStatus([this.session.gameError, text, this.lineup].filter(Boolean).join('\n'));
        // The leader's Start button adds a row to the footer.
        if (leaderChanged) this.layout();
    }

    showGameError() {
        this.show();
    }

    /** The status line can wrap to more lines, which moves what is under it, so lay out again. */
    setStatus(text) {
        if (this.statusText.text === text) return;
        this.statusText.setText(text);
        this.layout();
    }

    /** One press at a time: a second tap while the first is on its way does nothing (the flag lives on the visit). */
    async toggleReady() {
        const visit = this.visit;
        if (visit.readying) return;
        visit.readying = true;
        const ready = !this.session.you.ready;
        if (ready) this.sound.play('ready_sfx');
        try {
            await this.session.invoke('SetReady', ready);
            if (ready && visit.live) vibrate(30);
        } catch (err) {
            if (visit.live) this.setStatus(hubErrorMessage(err));
        } finally {
            visit.readying = false;
        }
    }

    async startGame() {
        const visit = this.visit;
        if (visit.starting) return;
        visit.starting = true;
        try {
            await this.session.invoke('StartGame');
        } catch (err) {
            if (visit.live) this.setStatus(hubErrorMessage(err));
        } finally {
            visit.starting = false;
        }
    }

    /** One tile per character, made once; refreshPicker() keeps them up to date with the roster. */
    buildPicker() {
        for (const key of CHARACTER_KEYS) {
            const img = this.add.image(0, 0, key).setDisplaySize(PICK_SIZE, PICK_SIZE);
            const ring = this.add.graphics();
            const tile = this.add.container(0, 0, [img, ring]).setSize(PICK_SIZE, PICK_SIZE);
            tile.key = key;
            tile.ring = ring;
            this.pickerStrip.add(tile);
            this.pickerTiles.push(tile);
        }
    }

    /**
     * Yours is outlined; any other can be tapped. Two players may wear the same face: the lobby does not say who
     * has which, because the bots pick theirs from the same faces when the game starts.
     */
    refreshPicker() {
        if (this.pickerTiles.length === 0) this.buildPicker();
        const you = this.session.you;
        for (const tile of this.pickerTiles) {
            const mine = tile.key === you.characterId;
            tile.mine = mine;
            tile.ring.clear()
                .lineStyle(mine ? 5 : 2, mine ? HEX.cyan : HEX.border, 1)
                .strokeRoundedRect(-PICK_SIZE / 2, -PICK_SIZE / 2, PICK_SIZE, PICK_SIZE, 10);
        }
    }

    /** The tile under a screen point, or null (also null for a point the strip's clip hides). */
    tileAt(x, y) {
        const {cell, view} = this.picker;
        if (view && (x < view.x || x > view.x + view.w)) return null;
        return this.pickerTiles.find(t =>
            Math.abs(x - (this.pickerStrip.x + t.x)) <= cell / 2 && Math.abs(y - t.y) <= cell / 2) ?? null;
    }

    pickerDown(pointer) {
        this.picker.drag = {startX: pointer.x, startScroll: this.picker.scroll, moved: false};
    }

    pickerMove(pointer) {
        const drag = this.picker.drag;
        if (!drag || !pointer.isDown) return;
        const dx = pointer.x - drag.startX;
        if (Math.abs(dx) > DRAG_SLOP) drag.moved = true;
        if (drag.moved && this.picker.mode === 'strip') this.setPickerScroll(drag.startScroll - dx);
    }

    pickerUp(pointer) {
        const drag = this.picker.drag;
        this.picker.drag = null;
        if (!drag || drag.moved) return;
        const tile = this.tileAt(pointer.x, pointer.y);
        if (tile && !tile.mine) this.pick(tile.key);
    }

    pickerWheel(pointer, objects, dx, dy) {
        if (this.picker.mode !== 'strip') return;
        this.setPickerScroll(this.picker.scroll + (Math.abs(dx) > Math.abs(dy) ? dx : dy));
    }

    /** The arrows move the strip by a view's width less one tile, so one tile stays in sight. */
    scrollPicker(direction) {
        const {view, cell} = this.picker;
        if (!view) return;
        const step = Math.max(cell, view.w - cell);
        this.setPickerScroll(this.picker.scroll + direction * step, true);
    }

    setPickerScroll(value, animate = false) {
        const scroll = Phaser.Math.Clamp(value, 0, this.picker.maxScroll);
        this.picker.scroll = scroll;
        const x = this.picker.view ? -scroll : 0;
        this.tweens.killTweensOf(this.pickerStrip);
        const place = () => { this.pickerStrip.x = x; };
        if (animate) motion.animate(this, {targets: this.pickerStrip, x, duration: 220, ease: 'Cubic.easeOut'}, {final: place});
        else place();
        this.updatePickerArrows();
    }

    updatePickerArrows() {
        const strip = this.picker.mode === 'strip';
        this.pickerPrev.setVisible(strip);
        this.pickerNext.setVisible(strip);
        this.pickerPrev.setEnabled(this.picker.scroll > 0);
        this.pickerNext.setEnabled(this.picker.scroll < this.picker.maxScroll);
    }

    async pick(characterId) {
        const visit = this.visit;
        const session = this.session;
        try {
            // The answer is this player's own updated entry (the lobby roster does not carry faces).
            const you = await session.invoke('ChangeCharacter', characterId);
            if (you && !session.closed && session.you?.id === you.id) session.you = you;
            if (visit.live) this.show();
        } catch (err) {
            if (visit.live) this.setStatus(hubErrorMessage(err));
        }
    }

    cleanup() {
        this.scale.off('resize', this.layout, this);
        this.input.off('pointermove', this.pickerMove, this);
        this.input.off('pointerup', this.pickerUp, this);
        this.input.off('wheel', this.pickerWheel, this);
        this.pickerClip.destroy();
        // The session stays open: it carries the player through the game. Quit closes it (see quit()).
    }

    layout() {
        const {width, height} = this.scale;
        const m = measure({width, height, safe: safeInsets()});
        const gap = m.space.md;
        this.background.setPosition(width / 2, height / 2)
            .setScale(Math.max(width / this.background.width, height / this.background.height));

        // Sizes first (text wraps to the column it sits in), then positions.
        const twoCol = m.columns === 2;
        const innerW = m.panelW - 2 * m.pad;
        const colW = twoCol ? (innerW - m.space.xl) / 2 : innerW;
        const quitW = Math.max(72, Math.round(76 * m.u));
        const topRowH = MIN_TOUCH;
        this.quitBtn.resize(quitW, topRowH, m.type.small);
        this.titleText.setFontSize(m.type.body);
        this.nameText.setFontSize(m.type.title + 4);
        this.fitName(colW);
        this.statusText.setFontSize(m.type.body).setWordWrapWidth(colW, true);

        // The buttons at the bottom: Ready (and Start for the leader) side by side when there is room.
        const buttons = [this.readyBtn, this.startBtn].filter(b => b.visible);
        const side = m.cls !== 'phone';
        const btnRows = side ? 1 : buttons.length;
        const footerH = btnRows * m.button.height + (btnRows - 1) * gap;

        // What is left for the hero (avatar) once the picker, the status and the footer have their room.
        const pickerCell = Math.min(m.compact ? 64 : 92, Math.max(52, colW / 4.2));
        const pickerRows = this.pickerRows(colW, pickerCell);
        const pickerH = pickerRows * pickerCell;
        const fixed = topRowH + gap + this.nameText.height + gap + pickerH + gap + this.statusText.height + m.space.lg + footerH;
        const maxCardH = m.panelH;
        let hero;
        if (twoCol) hero = Math.min(180, maxCardH - 2 * m.pad - topRowH - gap - this.nameText.height - gap - footerH - m.space.lg);
        else hero = Math.min(220, colW * 0.6, maxCardH - 2 * m.pad - fixed - gap);
        hero = Math.max(56, hero);

        // On a big screen the card hugs what is on it instead of filling the window.
        const needH = twoCol ? maxCardH : Math.min(maxCardH, 2 * m.pad + fixed + gap + hero);
        const cardH = m.cls === 'tablet' ? needH : maxCardH;
        const top = m.cy - cardH / 2;
        const left = m.left;
        drawPanel(this.panel, left, top, m.panelW, cardH, m.u);

        // Top row: the room code, and Quit in the corner.
        const rowY = top + m.pad + topRowH / 2;
        this.quitBtn.setPosition(left + m.panelW - m.pad - quitW / 2, rowY);
        this.titleText.setPosition(left + m.pad, rowY).setOrigin(0, 0.5);
        this.fitTitle(innerW - quitW - gap);

        const footerTop = top + cardH - m.pad - footerH;
        let y = rowY + topRowH / 2 + gap;
        const leftCx = twoCol ? left + m.pad + colW / 2 : m.cx;
        const rightCx = twoCol ? left + m.panelW - m.pad - colW / 2 : m.cx;

        if (twoCol) {
            // Left: you. Right: the picker and the status, centred in the space above the buttons.
            const blockH = hero + gap + this.nameText.height;
            const midY = (y + footerTop - m.space.lg) / 2;
            this.avatar?.setPosition(leftCx, midY - blockH / 2 + hero / 2).setScale(hero / 200);
            this.nameText.setPosition(leftCx, midY - blockH / 2 + hero + gap + this.nameText.height / 2);
            const rightH = pickerH + gap + this.statusText.height;
            let ry = midY - rightH / 2;
            const pickerBottom = this.layoutPicker(rightCx, ry, colW, pickerCell);
            this.statusText.setPosition(rightCx, pickerBottom + gap + this.statusText.height / 2);
        } else {
            // Centred in the room above the buttons, so a tall phone has no empty band in the middle.
            const blockH = hero + gap + this.nameText.height + gap + pickerH + gap + this.statusText.height;
            y += Math.max(0, (footerTop - m.space.lg - y - blockH) / 2);
            this.avatar?.setPosition(m.cx, y + hero / 2).setScale(hero / 200);
            y += hero + gap;
            this.nameText.setPosition(m.cx, y + this.nameText.height / 2);
            y += this.nameText.height + gap;
            const pickerBottom = this.layoutPicker(m.cx, y, colW, pickerCell);
            this.statusText.setPosition(m.cx, pickerBottom + gap + this.statusText.height / 2);
        }

        // The footer.
        if (side) {
            const w = Math.min(360, (innerW - (buttons.length - 1) * gap) / buttons.length);
            const start = m.cx - (buttons.length * w + (buttons.length - 1) * gap) / 2;
            buttons.forEach((b, i) => b.resize(w, m.button.height, m.type.button).setPosition(start + w / 2 + i * (w + gap), footerTop + m.button.height / 2));
        } else {
            buttons.forEach((b, i) => b.resize(innerW, m.button.height, m.type.button)
                .setPosition(m.cx, footerTop + m.button.height / 2 + i * (m.button.height + gap)));
        }
    }

    /** The alias in big letters, shrunk (never cut) to fit the column. */
    fitName(width) {
        for (let size = parseInt(this.nameText.style.fontSize, 10); size > 16 && this.nameText.width > width; size--) {
            this.nameText.setFontSize(size);
        }
    }

    fitTitle(width) {
        for (let size = parseInt(this.titleText.style.fontSize, 10); size > 13 && this.titleText.width > width; size--) {
            this.titleText.setFontSize(size);
        }
    }

    /** How many rows the picker takes in a column `width` wide with tiles `cell` px. */
    pickerRows(width, cell) {
        const count = this.pickerTiles.length || CHARACTER_KEYS.length;
        const maxCols = Math.max(3, Math.floor(width / cell));
        if (count > maxCols * 2) return 1;
        return count <= maxCols ? 1 : 2;
    }

    /**
     * The character picker, its first row's top at `top`. Up to two rows it is a grid; with more characters than two
     * rows hold it becomes one row that scrolls (drag, wheel or the arrows), so it never pushes the buttons off the
     * card however many characters there are. Returns the picker's bottom edge.
     */
    layoutPicker(cx, top, innerW, cell) {
        const count = this.pickerTiles.length;
        const picker = this.picker;
        if (count === 0) return top;
        const maxCols = Math.max(3, Math.floor(innerW / cell));
        const grid = count <= maxCols * 2;
        picker.mode = grid ? 'grid' : 'strip';
        const y = top + cell / 2;
        const scale = (cell - 8) / PICK_SIZE;

        if (grid) {
            // One row if they fit, else two balanced rows (7 is 4 + 3); a short last row is centred.
            const cols = count <= maxCols ? count : Math.ceil(count / 2);
            const rows = Math.ceil(count / cols);
            this.pickerTiles.forEach((tile, i) => {
                const row = Math.floor(i / cols);
                const inRow = Math.min(cols, count - row * cols);
                tile.setPosition(cx + ((i % cols) - (inRow - 1) / 2) * cell, y + row * cell).setScale(scale);
            });
            picker.cell = cell;
            picker.view = null;
            picker.maxScroll = 0;
            this.pickerStrip.clearMask();
            this.placePickerZone(cx - (cols * cell) / 2, top, cols * cell, rows * cell);
            this.setPickerScroll(0);
            return top + rows * cell;
        }

        // The arrows are touch targets: never under MIN_TOUCH either way.
        const arrowW = MIN_TOUCH;
        const arrowH = Math.max(MIN_TOUCH, Math.min(70, cell));
        const view = {x: cx - innerW / 2 + arrowW, w: innerW - 2 * arrowW};
        // Show whole tiles: the view is a whole number of cells wide, centred between the arrows.
        const visible = Math.max(1, Math.floor(view.w / cell));
        view.x += (view.w - visible * cell) / 2;
        view.w = visible * cell;
        this.pickerTiles.forEach((tile, i) => tile.setPosition(view.x + cell / 2 + i * cell, y).setScale(scale));

        picker.cell = cell;
        picker.view = view;
        picker.maxScroll = Math.max(0, count * cell - view.w);
        this.pickerClip.clear().fillStyle(0xffffff).fillRect(view.x, top, view.w, cell);
        this.pickerStrip.setMask(this.pickerClip.createGeometryMask());
        this.placePickerZone(view.x, top, view.w, cell);
        this.pickerPrev.resize(arrowW, arrowH, 32).setPosition(view.x - arrowW / 2 - 4, y);
        this.pickerNext.resize(arrowW, arrowH, 32).setPosition(view.x + view.w + arrowW / 2 + 4, y);

        // The first time, bring your own character into view.
        let scroll = picker.scroll;
        if (!picker.centred && this.session?.you) {
            const mine = this.pickerTiles.findIndex(t => t.key === this.session.you.characterId);
            if (mine >= 0) {
                scroll = mine * cell - (view.w - cell) / 2;
                picker.centred = true;
            }
        }
        this.setPickerScroll(scroll);
        return top + cell;
    }

    placePickerZone(x, y, w, h) {
        this.pickerZone.setPosition(x, y).setSize(w, h);
        this.pickerZone.input.hitArea.setTo(0, 0, w, h);
    }

    /** Leave the room for good and go back to the main menu. */
    quit() {
        leaveToMenu(this);
    }
}
