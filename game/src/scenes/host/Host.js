import {Scene} from "phaser";
import {HOST_CENTER_X, HOST_HEIGHT, HOST_WIDTH, PLACEHOLDER_KEYS} from "../../constants.js";
import {assetPath} from "../../core/season.js";
import {NetworkManager, serverBase} from "../../core/network.js";
import {enterFixedSize, fitImageToScreen} from "../../core/scaling.js";
import {applyVolume} from "../../core/hostSettings.js";
import {createTextButton} from "../../core/ui/Button.js";
import {hubErrorMessage} from "../../core/gameHub.js";
import {COLORS, HEX, prefersReducedMotion, textStyle} from "../../core/theme.js";
import {GameSession, getSession, leaveToMenu, loadHostSeat, saveHostSeat, setSession} from "../../core/session.js";
import {openOverlay, setInputEnabled} from "../../core/stage/overlay.js";
import {getMusic, loadStageMusic, playTrack} from "../../core/music.js";
import {TRACK} from "../../core/musicTracks.js";
import {listen} from "../../core/stage/listen.js";
import {beginVisit} from "../../core/stage/visit.js";
import {getNarration} from "../../core/narration/index.js";
import {LobbyBanter} from "../../core/narration/banter.js";
import {keysIn, narrationEntry} from "../../narration/registry.js";
import {showCaption} from "../../core/ui/Caption.js";
import {GamePicker} from "./GamePicker.js";
import {LobbyLineup} from "./LobbyLineup.js";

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

// The host's lobby. It creates the room once, then keeps the GameSession for the whole visit: when a game ends the
// director brings the host back here and the same room is reused (see core/director.js).
// The TV's own art, which no phone draws: its background, the lobby's mystery silhouettes and Turing Town's table
// (about 1 MB). Loaded here rather than in the Preloader, so a phone never downloads it. A key already loaded (a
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
    // Sounds only the TV plays: an answer that wins every vote crashing into the others (see core/ui/motion.js
    // knockOut), and the chat sound shared by every game (a message arrives on the TV).
    scene.load.setPath('audio');
    if (!scene.cache.audio.exists('crash_sfx')) scene.load.audio('crash_sfx', 'shared/sfx/crash_sfx.mp3');
    if (!scene.cache.audio.exists('message_sfx2')) scene.load.audio('message_sfx2', 'shared/sfx/message_sfx2.mp3');
    for (const key of ['pause_sfx', 'resume_sfx']) if (!scene.cache.audio.exists(key)) scene.load.audio(key, `shared/sfx/${key}.mp3`);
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
        const visit = this.visit;
        this.savingGames = false;
        this.startPulse = null;
        this.starting = false;
        this.lineup = new LobbyLineup(this);
        this.banter = null;
        this.gag = null;
        this.knownIds = null;
        this.wasStartable = false;
        this.events.once('shutdown', () => this.cleanup());

        // Lobby music. It keeps playing into the game and then follows the stages (see minigames/stageMusic.js).
        playTrack(this.game, TRACK.lobby);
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
        // The games panel (see GamePicker.js): a tap sends the change, and the server's answer redraws it.
        this.games = new GamePicker(this, {onChange: change => this.saveGames(change)});
        // Errors (room could not be created, game could not start) show just under the games panel.
        this.statusText = this.add.text(HOST_CENTER_X, 0, '',
            textStyle('bodyOnArt', {fontSize: '22px', color: COLORS.pink})).setOrigin(0.5);
        createTextButton(this, SETTINGS_X, MARQUEE_Y + MARQUEE_H / 2, 'Settings', () => this.openOverlay('HostSettings'), {width: SETTINGS_W, height: 60, fontSize: '24px'});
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
        const saying = narration.sayIfQuiet(key);

        this.gag?.destroy();
        const gag = showCaption(this, key, {centerY: GAG_Y, fit: true, fade: true});
        this.gag = gag;
        const hide = () => {
            gag.destroy();
            if (this.gag === gag) this.gag = null;
        };
        // Until the line ends, or for its length when the TV may not play sound yet (nobody has clicked it).
        saying.then(result => {
            if (!gag.active) return;
            if (result === 'missing' || result === 'blocked') this.time.delayedCall(narrationEntry(key).durationMs + 900, hide);
            else hide();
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

    /** The lineup on the floor (see LobbyLineup.js), and the marquee's count and Start button. */
    drawRoster(roster) {
        this.lineup.draw(roster, this.state?.settings?.maxPlayers);
        this.updateLobbyStatus();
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

    /** Redraws the games panel; errors go just under it. */
    drawGames() {
        this.statusText.setY(this.games.draw(this.state) + 22);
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
        if (this.games) this.drawGames();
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
