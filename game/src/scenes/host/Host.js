import * as Phaser from "phaser";
import {Scene} from "phaser";
import {HOST_CENTER_X, HOST_HEIGHT, HOST_WIDTH, PLACEHOLDER_KEYS} from "../../constants.js";
import {assetPath} from "../../core/season.js";
import {NetworkManager, serverBase} from "../../core/network.js";
import {enterFixedSize, fitImageToScreen} from "../../core/scaling.js";
import {applyVolume} from "../../core/hostSettings.js";
import {createTextButton} from "../../core/ui/Button.js";
import {hubErrorMessage} from "../../core/gameHub.js";
import {createPlaceholderAvatar} from "../../core/characters.js";
import {COLORS, HEX, prefersReducedMotion, textStyle} from "../../core/theme.js";
import {drawPlate} from "../../core/ui/Plate.js";
import {GameSession, getSession, leaveToMenu, loadHostSeat, saveHostSeat, setSession} from "../../core/session.js";
import {openOverlay, setInputEnabled} from "../../core/stage/overlay.js";
import {getMusic, LOBBY_TRACK, loadStageMusic, playTrack} from "../../core/music.js";
import {lineupLine} from "../../core/lineup.js";
import {listen} from "../../core/stage/listen.js";
import {beginVisit} from "../../core/stage/visit.js";
import {fadeIn, popIn, pulse} from "../../core/ui/motion.js";
import {getNarration} from "../../core/narration/index.js";
import {LobbyBanter} from "../../core/narration/banter.js";
import {keysIn, narrationEntry, SPEAKERS} from "../../narration/registry.js";

// The gag caption: between the games panel and the heads of the lineup.
const GAG_Y = 400;

// Overlay scenes launched on top of the lobby (see scenes/host/overlays).
const OVERLAYS = ['HostSettings', 'QuitConfirm'];

// The marquee plate runs along the top of the screen; Start and Settings sit at its right end.
const MARQUEE_Y = 20;
const MARQUEE_H = 80;
const MARQUEE_LEFT = 24;
const MARQUEE_RIGHT = HOST_WIDTH - 24;
const SETTINGS_W = 160;
const START_W = 250;
const SETTINGS_X = MARQUEE_RIGHT - 28 - SETTINGS_W / 2;
const START_X = SETTINGS_X - SETTINGS_W / 2 - 16 - START_W / 2;

// The games panel under the marquee: a row of chips (AI picks, then one per game), then the toggles row (the Saboteur
// and, for a single game, the final reveal).
const PANEL_TOP = 120;
const LINEUP_Y = 150;
const GAMES_LABEL_Y = 190;
const GAMES_ROW_Y = 238;
const REVEAL_ROW_Y = 298;
const CHIP_W = 230;
const CHIP_GAP = 16;
const TOGGLE_W = 340;

// The Saboteur setting (RoomSettings.Saboteur on the server): its chip's words, and what a tap moves it to.
const SABOTEUR_MODES = {
    Off: {label: 'OFF', next: 'On'},
    On: {label: 'ON ✓', next: 'AiDecides'},
    AiDecides: {label: 'AI DECIDES ✓', next: 'Off'},
};

// The host's lobby. It creates the room once, then keeps the GameSession for the whole visit: when a game ends the
// director brings the host back here and the same room is reused (see core/director.js).
// The TV's own art, which no phone draws: its background, the lobby's mystery silhouettes and Turing Town's table
// (about 13 MB). Loaded here rather than in the Preloader, so a phone never downloads it. A key already loaded (a
// second visit) is not fetched again.
function loadTvArt(scene) {
    const load = (key, file) => {
        if (!scene.textures.exists(key)) scene.load.image(key, file);
    };
    scene.load.setPath('assets');
    load('background_tv', assetPath('background_tv', 'background_tv.jpg'));
    load('table', 'table.png');
    scene.load.setPath('assets/characters');
    PLACEHOLDER_KEYS.forEach(key => load(key, `${key}.png`));
}

export class Host extends Scene {
    constructor() {
        super("Host");
    }

    preload() {
        loadTvArt(this);
    }

    async create() {
        // Scale the game to fit the host screen 16:9
        enterFixedSize(this.scale, HOST_WIDTH, HOST_HEIGHT);

        // Server-authoritative room state; defaults are replaced once the room exists.
        this.state = {phase: 'Lobby', playerCount: 0, settings: {maxPlayers: 0, familyFriendly: true}, serverMaxPlayers: 0, minPlayers: 1};
        applyVolume(this.game);
        // Input may have been left off if the scene stopped while an overlay was open.
        this.setInputEnabled(true);

        // This visit's token: a reply that arrives after the host left (or after a later visit began) touches nothing.
        this.visit = beginVisit(this);
        // Who was ready when this visit last looked (a reused scene must not compare against an old visit's list).
        this.readyIds = null;
        // The seats, and the ready seats, the lineup last drew this visit: only a change animates (null: draw still).
        this.shownIds = null;
        this.shownReady = null;
        const visit = this.visit;
        this.savingGames = false;
        this.startPulse = null;
        this.starting = false;
        this.rosterItems = [];
        this.placeholderOf = new Map();
        this.banter = null;
        this.gag = null;
        this.knownIds = null;
        this.wasStartable = false;
        this.events.once('shutdown', () => this.cleanup());

        // Lobby music. It keeps playing into the game and then follows the stages (see minigames/stageMusic.js).
        playTrack(this.game, LOBBY_TRACK);
        loadStageMusic(this);

        // Add a background image for the host
        fitImageToScreen(this, 'background_tv');

        // ESC asks to quit. While an overlay is open this scene's input is off, so the overlay handles ESC instead.
        this.input.keyboard.on('keydown-ESC', () => this.openOverlay('QuitConfirm'));

        // Buttons first so they show even while the room is being created.
        // Disabled until enough players have joined (see applyState).
        this.buildMarquee();
        this.startBtn = createTextButton(this, START_X, MARQUEE_Y + MARQUEE_H / 2, 'Start Game', () => this.startGame(),
            {width: START_W, height: 60, fontSize: '26px', variant: 'primary'});
        this.startBtn.setEnabled(false);
        // The games panel: one plate behind the lineup line, the hint and the chips (sized in drawGames).
        this.gamesPanel = this.add.graphics();
        // Errors (room could not be created, game could not start) show just under the games panel.
        this.statusText = this.add.text(HOST_CENTER_X, 0, '',
            textStyle('bodyOnArt', {fontSize: '22px', color: COLORS.pink})).setOrigin(0.5);
        createTextButton(this, SETTINGS_X, MARQUEE_Y + MARQUEE_H / 2, 'Settings', () => this.openOverlay('HostSettings'), {width: SETTINGS_W, height: 60, fontSize: '24px'});
        // What tonight is: the games (the AI's pick or the host's), and the side with more points at the end wins.
        this.lineupText = this.add.text(HOST_CENTER_X, LINEUP_Y, '',
            textStyle('instruction', {fontSize: '24px', color: COLORS.cyan, align: 'center', wordWrap: {width: 1000, useAdvancedWrap: true}})).setOrigin(0.5);
        this.add.text(HOST_CENTER_X, GAMES_LABEL_Y, 'Tap the games in the order to play them, or let the AI pick',
            textStyle('name', {fontSize: '20px', color: COLORS.textMuted})).setOrigin(0.5);
        this.gameChips = [];
        this.drawGames();

        // Initialize the network manager
        this.network = new NetworkManager({baseUrl: serverBase()});

        try {
            await this.openRoom(visit);
        } catch (err) {
            if (visit.live) this.statusText.setText(err.message);
        }
    }

    /**
     * Creates the room (or reuses the one from before the game, or goes back into the one this tab hosted before a
     * refresh) and connects to it.
     */
    async openRoom(visit) {
        let session = getSession(this);
        const saved = session?.role === 'host' ? null : loadHostSeat();
        if (saved) {
            // A refreshed TV: back into its room. The join brings the room's state, and the director the game's stage.
            session = new GameSession(this.game, {role: 'host', roomCode: saved.roomCode, hostToken: saved.hostToken, lobbyKey: 'Host'});
            setSession(this.game, session);
        } else if (session?.role !== 'host') {
            const room = await this.network.post('/api/room/create');
            // Left before the room was made: nobody claims it, and the server drops it after a while.
            if (!visit.live) return;

            session = new GameSession(this.game, {role: 'host', roomCode: room.roomCode, hostToken: room.hostToken, lobbyKey: 'Host'});
            setSession(this.game, session);
            saveHostSeat({roomCode: room.roomCode, hostToken: room.hostToken});
            this.applyState(room.state);
        } else if (session.room) {
            this.applyState(session.room);
        }

        this.session = session;
        if (session.gameError) this.statusText.setText(session.gameError);
        this.roomCode = session.roomCode;
        this.network.setHeader('X-Host-Token', session.hostToken);

        this.codeText.setText(this.roomCode);

        // The player count and settings, pushed by the server whenever they change (limits depend on who has joined).
        // All three stop when this visit ends.
        listen(this, session, 'room', this.applyState);
        // Who has joined, shown as anonymous seats (the lobby does not say who is who).
        listen(this, session, 'roster', this.onRoster);
        listen(this, session, 'gameError', this.showGameError);

        // Real-time connection: lets the host start the game and moves every screen along with it.
        // Closed, or the room is gone: the session has already gone back to the menu.
        if (!await session.open() || !visit.live) return;
        this.readyIds = new Set(session.roster.filter(p => p.ready).map(p => p.id));
        this.knownIds = new Set(session.roster.map(p => p.id));
        this.drawRoster(session.roster);
        this.wasStartable = this.canStart();
        this.startBanter(visit);
    }

    /** A roster update: chimes when someone has just readied up, then redraws the lineup; the cast quips about both. */
    onRoster(roster) {
        const ready = new Set(roster.filter(p => p.ready).map(p => p.id));
        if (this.readyIds && [...ready].some(id => !this.readyIds.has(id))) this.sound.play('ready_sfx');
        this.readyIds = ready;
        // Only people are in the lobby (bots take their seats when the game starts), so a join gag says nothing about bots.
        const joined = this.knownIds && roster.some(p => !this.knownIds.has(p.id));
        this.knownIds = new Set(roster.map(p => p.id));
        this.drawRoster(roster);

        const startable = this.canStart();
        if (startable && !this.wasStartable) this.banter?.allReady();
        else if (joined) this.banter?.joined();
        this.wasStartable = startable;
    }

    /** The town cast's gags while the room fills up (see core/narration/banter.js). They stop when the lobby closes. */
    startBanter(visit) {
        this.banter = new LobbyBanter({
            say: key => this.sayGag(key),
            pools: {join: keysIn('lobby_join'), wait: keysIn('lobby_wait'), ready: keysIn('lobby_ready')},
            setTimeout: (callback, ms) => window.setTimeout(() => {
                if (visit.live) callback();
            }, ms),
            clearTimeout: id => window.clearTimeout(id),
            now: () => Date.now(),
        });
        this.banter.start();
    }

    /** Says a gag if nothing else is being said, with the speaker's name and words on a plate while it lasts. */
    sayGag(key) {
        const narration = getNarration(this.game);
        if (narration.busy) return;
        narration.sayIfQuiet(key);

        const {speaker, transcript, durationMs} = narrationEntry(key);
        this.gag?.destroy();
        const box = this.add.container(HOST_CENTER_X, GAG_Y).setDepth(20);
        const name = this.add.text(0, 0, (SPEAKERS[speaker] ?? SPEAKERS.announcer).toUpperCase(),
            textStyle('meta', {fontSize: '16px', color: COLORS.gold})).setOrigin(0.5, 0);
        const words = this.add.text(0, 0, transcript, textStyle('instruction', {
            fontSize: '24px', align: 'center', stroke: undefined, strokeThickness: 0, wordWrap: {width: 820, useAdvancedWrap: true},
        })).setOrigin(0.5, 0);
        const height = 20 + name.height + 4 + words.height;
        const width = Math.max(name.width, words.width) + 48;
        name.setY(-height / 2 + 10);
        words.setY(name.y + name.height + 4);
        const plate = drawPlate(this.add.graphics(), -width / 2, -height / 2, width, height);
        box.add([plate, name, words]);
        fadeIn(this, box);
        this.gag = box;
        this.time.delayedCall(durationMs + 900, () => {
            if (this.gag !== box) return;
            box.destroy();
            this.gag = null;
        });
    }

    cleanup() {
        this.banter?.stop();
        this.banter = null;
        OVERLAYS.forEach(key => this.scene.stop(key));
        // Without a session (the room never opened) nothing else will stop the lobby music. With one, it carries on
        // into the game and the session stops it when the room is left.
        if (!getSession(this)) getMusic(this.game).stop(400);
        // The session stays open: it carries the room through the game. Quit closes it (see quit()).
    }

    showGameError(message) {
        this.statusText.setText(message);
    }

    /**
     * The dark plate along the top of the screen: join code on the left, how many have joined in the middle, and
     * (set up in create) the Start and Settings buttons on the right.
     */
    buildMarquee() {
        const left = MARQUEE_LEFT;
        const width = MARQUEE_RIGHT - MARQUEE_LEFT;
        this.add.graphics()
            .lineStyle(10, HEX.cyan, 0.1).strokeRoundedRect(left, MARQUEE_Y, width, MARQUEE_H, 18)
            .fillStyle(HEX.bgDeep, 0.88).fillRoundedRect(left, MARQUEE_Y, width, MARQUEE_H, 18)
            .lineStyle(2, HEX.cyan, 0.85).strokeRoundedRect(left, MARQUEE_Y, width, MARQUEE_H, 18);

        this.add.text(left + 28, MARQUEE_Y + 18, 'JOIN CODE', textStyle('meta', {fontSize: '16px'})).setOrigin(0, 0.5);
        this.codeText = this.add.text(left + 28, MARQUEE_Y + 52, '- - - -', textStyle('code', {fontSize: '44px'})).setOrigin(0, 0.5);

        this.needText = this.add.text(560, MARQUEE_Y + MARQUEE_H / 2, '', textStyle('instruction', {fontSize: '26px', stroke: undefined, strokeThickness: 0})).setOrigin(0.5);

        // Players X/MAX in the bottom-right corner of the screen.
        const bx = HOST_WIDTH - 24;
        const by = HOST_HEIGHT - 16;
        this.countBg = this.add.graphics()
            .fillStyle(HEX.bgDeep, 0.85).fillRoundedRect(bx - 130, by - 62, 130, 62, 14)
            .lineStyle(2, HEX.cyan, 0.85).strokeRoundedRect(bx - 130, by - 62, 130, 62, 14);
        this.add.text(bx - 65, by - 50, 'PLAYERS', textStyle('meta', {fontSize: '14px'})).setOrigin(0.5);
        this.countText = this.add.text(bx - 65, by - 24, '0/0', textStyle('code', {fontSize: '34px'})).setOrigin(0.5);
    }

    /** A slow pulse on Start while the game can be started. Skipped when the viewer prefers reduced motion. */
    pulseStart(on) {
        if (prefersReducedMotion() || !this.startBtn) return;
        if (on && !this.startPulse) {
            this.startPulse = this.tweens.add({targets: this.startBtn, scale: 1.05, duration: 900, yoyo: true, repeat: -1, ease: 'Sine.easeInOut'});
        } else if (!on && this.startPulse) {
            this.startPulse.remove();
            this.startPulse = null;
            this.startBtn.setScale(1);
        }
    }

    /** How many players are ready, and whether every joined player is. */
    readyStatus() {
        const roster = this.session?.roster ?? [];
        const ready = roster.filter(p => p.ready).length;
        return {ready, total: roster.length, all: roster.length > 0 && ready === roster.length};
    }

    /** The game can start once enough players joined and every one of them is ready. */
    canStart() {
        const {playerCount, minPlayers, phase} = this.state;
        return phase === 'Lobby' && playerCount >= minPlayers && this.readyStatus().all;
    }

    /** "X/MAX" in the corner, the line in the marquee, and whether Start is enabled. */
    updateLobbyStatus() {
        if (!this.needText) return;
        const {playerCount, minPlayers, phase, settings} = this.state;
        this.countText.setText(`${playerCount}/${settings.maxPlayers || '?'}`);
        const {ready, all} = this.readyStatus();
        if (phase !== 'Lobby') this.needText.setText('Game in progress').setColor(COLORS.textMuted);
        else if (playerCount < minPlayers) this.needText.setText(`Need ${minPlayers - playerCount} more to start`).setColor(COLORS.gold);
        else if (all) this.needText.setText('Everyone is ready!').setColor(COLORS.green);
        else this.needText.setText(`${ready} of ${playerCount} ready`).setColor(COLORS.gold);

        const startable = this.canStart();
        this.startBtn?.setEnabled(startable);
        this.pulseStart(startable);
    }

    /** Each player keeps the same silhouette for as long as they are in the lobby (the roster is sorted by name). */
    placeholderIndex(player) {
        if (!this.placeholderOf.has(player.id)) {
            const used = new Set(this.placeholderOf.values());
            let index = 0;
            while (used.has(index)) index++;
            this.placeholderOf.set(player.id, index);
        }
        return this.placeholderOf.get(player.id);
    }

    /**
     * Draws the lineup on the floor: one slot for each seat the room allows, filled by the players who have joined.
     * Seats still open show a dashed circle, so everyone can see how many are expected.
     */
    drawRoster(roster) {
        this.rosterItems.forEach(item => item.destroy());
        this.rosterItems = [];
        // Forget silhouettes of players who are gone, so their pick can be reused.
        const ids = new Set(roster.map(p => p.id));
        for (const id of this.placeholderOf.keys()) if (!ids.has(id)) this.placeholderOf.delete(id);

        const slots = Math.max(this.state?.settings?.maxPlayers ?? 0, roster.length, 1);
        const gap = Math.min(250, (HOST_WIDTH - 180) / slots);
        const size = Math.min(180, gap * 0.82);
        const startX = HOST_CENTER_X - ((slots - 1) * gap) / 2;
        const feet = 640;
        const y = feet - size / 2;

        // The first drawing of a visit stays still; after that a new seat pops in and a newly ready badge pulses.
        const shown = this.shownIds;
        const shownReady = this.shownReady;
        this.shownIds = ids;
        this.shownReady = new Set(roster.filter(p => p.ready).map(p => p.id));

        for (let i = 0; i < slots; i++) {
            const x = startX + i * gap;
            const player = roster[i];
            if (player) {
                const avatar = createPlaceholderAvatar(this, x, y, size, this.placeholderIndex(player), {dim: !player.connected});
                this.rosterItems.push(avatar);
                // Ready players are covered in green and cut to the ring drawn around them.
                if (player.ready) this.rosterItems.push(...this.drawReadyOverlay(avatar, x, y, size));
                const badge = this.drawReadyBadge(x, feet + 28, player.ready);
                this.rosterItems.push(badge);
                if (shown && !shown.has(player.id)) popIn(this, avatar);
                else if (shownReady && player.ready && !shownReady.has(player.id)) pulse(this, badge, {scale: 1.15, duration: 180});
                if (!player.connected) {
                    this.rosterItems.push(this.add.text(x, feet + 56, 'Reconnecting…',
                        textStyle('bodyOnArt', {fontSize: '16px', color: COLORS.pink})).setOrigin(0.5));
                }
            } else {
                this.rosterItems.push(this.drawEmptySeat(x, y, size));
            }
        }
        this.updateLobbyStatus();
    }

    /**
     * A green wash over the character's shape (same art, tinted and added on top), a glowing ring around it, and the
     * character clipped to that ring so nothing pokes out past it. Returns the ring and the mask shape, which the
     * caller destroys along with the avatar.
     */
    drawReadyOverlay(avatar, x, y, size) {
        const wash = this.add.image(0, 0, avatar.list[0].texture.key).setDisplaySize(size, size)
            .setTintFill(HEX.green).setBlendMode(Phaser.BlendModes.ADD).setAlpha(0.4);
        avatar.add(wash);
        const radius = size * 0.44;
        const clip = this.make.graphics({x, y}, false).fillStyle(0xffffff).fillCircle(0, 0, radius);
        avatar.setMask(clip.createGeometryMask());
        const ring = this.add.graphics().setPosition(x, y).setAlpha(avatar.alpha)
            .lineStyle(12, HEX.green, 0.18).strokeCircle(0, 0, radius)
            .lineStyle(4, HEX.green, 0.95).strokeCircle(0, 0, radius);
        return [ring, clip];
    }

    /** "READY" in a solid green pill, or "NOT READY" in a dark pill with a gold edge: distinct by color and shape. */
    drawReadyBadge(x, y, ready) {
        const label = this.add.text(0, 0, ready ? 'READY ✓' : 'NOT READY', textStyle('meta', {fontSize: '18px', color: ready ? COLORS.bgDeep : COLORS.gold})).setOrigin(0.5);
        const w = label.width + 28, h = 30;
        const bg = this.add.graphics();
        if (ready) bg.fillStyle(HEX.green, 1).fillRoundedRect(-w / 2, -h / 2, w, h, h / 2);
        else bg.fillStyle(HEX.bgDeep, 0.9).fillRoundedRect(-w / 2, -h / 2, w, h, h / 2).lineStyle(2, HEX.gold, 0.9).strokeRoundedRect(-w / 2, -h / 2, w, h, h / 2);
        return this.add.container(x, y, [bg, label]);
    }

    /** A dashed circle with "Waiting..." for a seat nobody has taken. */
    drawEmptySeat(x, y, size) {
        const radius = size * 0.36;
        const ring = this.add.graphics();
        ring.fillStyle(HEX.bgDeep, 0.35).fillCircle(0, 0, radius);
        ring.lineStyle(3, HEX.cyan, 0.7);
        const segments = 20;
        for (let k = 0; k < segments; k += 2) {
            ring.beginPath();
            ring.arc(0, 0, radius, (k / segments) * Math.PI * 2, ((k + 1) / segments) * Math.PI * 2);
            ring.strokePath();
        }
        const label = this.add.text(0, 0, 'Waiting…', textStyle('bodyOnArt', {fontSize: '18px'})).setOrigin(0.5);
        if (label.width > radius * 1.8) label.setScale(radius * 1.8 / label.width);
        // The ring and its label are drawn around (0, 0) and the container puts them on the seat.
        return this.add.container(x, y, [ring, label]);
    }

    /** Runs an overlay scene on top of the lobby and blocks lobby input (pointer and keyboard) until it closes. */
    openOverlay(key) {
        openOverlay(this, key);
    }

    setInputEnabled(on) {
        setInputEnabled(this, on);
    }

    /** Leave the lobby for good: closes the room connection and goes back to the main menu. */
    quit() {
        leaveToMenu(this);
    }

    /**
     * The games panel: "AI picks" and one chip per game the room offers. Tapping a game adds it to the order (its
     * number shows on the chip) or takes it out; "AI picks" clears the order. Under them, the Saboteur setting (off, on,
     * or the AI decides) and, with exactly one game picked, a toggle choosing whether the final reveal (every role,
     * Humans vs AI) follows it. The server decides; this only redraws.
     */
    drawGames() {
        this.gameChips.forEach(chip => chip.destroy());
        this.gameChips = [];
        const {availableGames = [], settings = {}, phase} = this.state;
        const picked = settings.games ?? [];
        // One line: a long lineup shrinks to fit the panel instead of wrapping into the hint under it.
        this.lineupText.setText(`GAME NIGHT: HUMANS VS AI. ${lineupLine(this.state)}`).setFontSize(24);
        for (let size = 24; this.lineupText.height > size * 1.6 && size > 16; ) this.lineupText.setFontSize(size -= 1);

        const chips = [{id: null, title: 'AI picks'}, ...availableGames];
        const rowW = chips.length * CHIP_W + (chips.length - 1) * CHIP_GAP;
        chips.forEach((game, i) => {
            const order = game.id === null ? -1 : picked.indexOf(game.id);
            const on = game.id === null ? picked.length === 0 : order >= 0;
            const label = order >= 0 ? `${order + 1}. ${game.title}` : game.title;
            const x = HOST_CENTER_X - rowW / 2 + CHIP_W / 2 + i * (CHIP_W + CHIP_GAP);
            // Picked chips are solid green with their number; the rest are dark with a cyan edge.
            const chip = createTextButton(this, x, GAMES_ROW_Y, on ? `✓ ${label}` : label, () => this.pickGame(game.id),
                {width: CHIP_W, height: 56, fontSize: '22px', variant: on ? 'on' : 'chip'});
            chip.setEnabled(phase === 'Lobby');
            this.gameChips.push(chip);
        });

        // The toggles row: the Saboteur always, the final reveal beside it for a single game.
        const single = picked.length === 1;
        const saboteur = SABOTEUR_MODES[settings.saboteur] ? settings.saboteur : 'Off';
        const toggle = createTextButton(this, single ? HOST_CENTER_X - TOGGLE_W / 2 - CHIP_GAP / 2 : HOST_CENTER_X, REVEAL_ROW_Y,
            `Saboteur: ${SABOTEUR_MODES[saboteur].label}`, () => this.saveGames({saboteur: SABOTEUR_MODES[saboteur].next}),
            {width: TOGGLE_W, height: 50, fontSize: '20px', variant: saboteur === 'Off' ? 'chip' : 'on'});
        toggle.setEnabled(phase === 'Lobby');
        this.gameChips.push(toggle);

        if (single) {
            const reveal = createTextButton(this, HOST_CENTER_X + TOGGLE_W / 2 + CHIP_GAP / 2, REVEAL_ROW_Y,
                `Final reveal: ${settings.finalReveal ? 'ON ✓' : 'OFF'}`, () => this.saveGames({finalReveal: !settings.finalReveal}),
                {width: TOGGLE_W, height: 50, fontSize: '20px', variant: settings.finalReveal ? 'on' : 'chip'});
            reveal.setEnabled(phase === 'Lobby');
            this.gameChips.push(reveal);
        }

        // The plate holds the toggles row; errors go just under it.
        const panelW = Math.max(rowW, 1000) + 48;
        const panelBottom = REVEAL_ROW_Y + 25 + 16;
        drawPlate(this.gamesPanel, HOST_CENTER_X - panelW / 2, PANEL_TOP, panelW, panelBottom - PANEL_TOP);
        this.statusText.setY(panelBottom + 22);
    }

    /** "AI picks" (id null) clears the order; a game is added to the end of the order, or taken out if it is in it. */
    pickGame(id) {
        const picked = this.state.settings?.games ?? [];
        const games = id === null ? [] : picked.includes(id) ? picked.filter(g => g !== id) : [...picked, id];
        this.saveGames({games});
    }

    async saveGames(change) {
        if (this.savingGames) return;
        this.savingGames = true;
        const visit = this.visit;
        try {
            await this.updateSettings(change);
            if (visit.live) this.statusText.setText('');
        } catch (err) {
            if (visit.live) this.statusText.setText(err.message);
        } finally {
            if (visit.live) this.savingGames = false;
        }
    }

    /**
     * Sends a settings change (host only). The server's answer is applied, unless a newer change was sent meanwhile or
     * the lobby was left (the newest answer wins). Its refusal is thrown as an Error.
     */
    async updateSettings(change) {
        const visit = this.visit;
        const request = this.settingsRequest = (this.settingsRequest ?? 0) + 1;
        const state = await this.network.put(`/api/room/${encodeURIComponent(this.roomCode)}/settings`, change);
        if (visit.live && request === this.settingsRequest) this.applyState(state);
    }

    /** Stores the latest server state and tells any open overlay (e.g. HostSettings) about it. */
    applyState(state) {
        const seatsChanged = this.state?.settings?.maxPlayers !== state.settings?.maxPlayers;
        this.state = state;
        this.updateLobbyStatus();
        if (this.gameChips) this.drawGames();
        // The lineup shows one seat per allowed player, so it is redrawn when the host changes the limit.
        if (seatsChanged && this.session) this.drawRoster(this.session.roster);
        this.events.emit('state', state);
    }

    async startGame() {
        if (!this.session?.joined || this.starting) return;
        const visit = this.visit;
        this.starting = true;
        this.statusText.setText('');
        try {
            // The server moves everyone to the tutorial; the director then switches screens (see core/director.js).
            await this.session.invoke('StartGame');
        } catch (err) {
            if (visit.live) this.statusText.setText(hubErrorMessage(err));
        } finally {
            if (visit.live) this.starting = false;
        }
    }
}
