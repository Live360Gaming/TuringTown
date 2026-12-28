import {followNarration} from './narration/index.js';
import * as Phaser from 'phaser';
import {buildGameHub, FINAL_JOIN_ERRORS, hubErrorMessage, HubConnectionState} from './gameHub.js';
import {GameDirector} from './director.js';
import {ROBOT_KEYS} from '../constants.js';
import {getMusic} from './music.js';
import {followStageMusic} from '../minigames/stageMusic.js';
import {createReconnector} from './reconnect.js';
import {credentials} from './credentials.js';
import {hostSeat} from './hostSeat.js';
import {leaveSession} from './leave.js';
import {hideLinkBanner, showLinkBanner} from './ui/LinkBanner.js';
import {keepRunning} from './background.js';
import {followPause} from './pause.js';
import {acceptsProgress, acceptsState, mergeYou, newerYours, presenceChanges, robotFor} from './sessionState.js';

const REGISTRY_KEY = 'session';
/** A typing indicator with no update for this long is dropped (a phone that went away mid-sentence). */
const TYPING_EXPIRY_MS = 30000;
/** A message the main menu shows once, e.g. the goodbye when the host closes the room. */
export const MENU_NOTICE_KEY = 'menuNotice';
/** How often a player's saved seat is marked as still in use while joined (see core/credentials.js). */
const TOUCH_MS = 30000;
const RECONNECTING = 'Reconnecting...';
const CONNECTING = 'Connecting...';

/**
 * One player's or the host's live connection to a room, and everything the server has told them about it.
 * It outlives scenes: scenes read it and listen to it, but never create or stop the connection.
 *
 * Events: 'state' (state), 'roster' (roster), 'room' (the lobby's settings and limits), 'chat' (message), 'transcript'
 * (the whole chat again, after a reconnect), 'typing' (Set of player ids), 'progress' ({stageSeq, done, total}),
 * 'yours' (what yours() returns changed), 'link' ('connecting' | 'online' | 'reconnecting'), 'secret' (what only this player was told), 'gameError' (message:
 * the night could not start its game, shown in the lobby), and
 * 'presence' ({player, status}) with status 'disconnected' | 'reconnected' | 'removed' when someone drops, comes
 * back, or is cleared from the lobby.
 *
 * The server is the only source of truth. The state is always a full snapshot, so a screen can render from
 * `session.state` alone, whether it was open when the stage began or opened late (a refreshed phone). Every state
 * carries `seq`, which only goes up: a state older than the one shown (a join snapshot that crossed a broadcast) is
 * dropped, so the screen never steps back. `stageSeq` goes up on every new stage and names it (Continue and progress).
 *
 * Connection: the session owns reconnecting (one coordinator, core/reconnect.js). From a drop until the room is
 * joined again it shows "Reconnecting..." and refuses `invoke` at once, so nothing is queued or sent twice. The
 * server's join result then restores the seat, the stage and what this player already did (`yours()`).
 */
export class GameSession extends Phaser.Events.EventEmitter {
    constructor(game, {role, roomCode, lobbyKey, hostToken = null, playerId = null, playerToken = null}) {
        super();
        this.game = game;
        this.role = role; // 'host' | 'player'
        this.roomCode = roomCode;
        this.lobbyKey = lobbyKey;
        this.hostToken = hostToken;
        this.playerId = playerId;
        this.playerToken = playerToken;

        this.state = null;
        this.roster = [];
        // The lobby's settings and limits ({phase, playerCount, settings, serverMaxPlayers, minPlayers}), pushed by the server.
        this.room = null;
        // Something only this player was told ({kind, title, text, gameId}): the night's Saboteur. Never on `you`, which the
        // roster overwrites. `secretSeen` is set once its card has been dismissed.
        this.secret = null;
        this.secretSeen = false;
        this.transcript = [];
        // The game the transcript belongs to (see setState).
        this.transcriptGameId = null;
        // Players who are typing right now (humans and bots alike), id -> expiry timer.
        this.typing = new Map();
        this.you = null;
        // This player's anonymous seat in the lobby roster (lobby seats carry no name, face or game id).
        this.youKey = null;
        // What is this player's own in the current stage, from the last join or the server's YourTurn (see yours()).
        this.joinYours = null;
        this.progress = {stageSeq: 0, done: 0, total: 0};
        // Why the last game could not start, until the room leaves the lobby again.
        this.gameError = null;
        this.clockOffsetMs = 0;
        // When the stage on show began (our clock), or null when this client came in while it was already on.
        this.stageSeenAt = null;
        // When this client saw the pause that is on now start, or null.
        this.pausedSince = null;
        // Ids of players who have been revealed as bots. Empty until a bot is found.
        this.unmasked = new Set();
        // The order seats were first seen in, so everyone keeps their place (see seatedRoster).
        this.seatOrder = null;

        this.connection = null;
        this.director = null;
        this.closed = false;
        // True from a successful join until the connection drops: only then may anything be sent.
        this.joined = false;
        this.link = 'connecting';
        this.reconnector = null;
        this.unwatch = null;
        // {promise, resolve, reject} of the first join, from connect() on.
        this.firstJoin = null;
        // The leave in flight (core/leave.js), so a second Quit waits for the same one.
        this.leaving = null;
        // The TV's followers (attachDirector), each a function that stops it.
        this.stopNarration = null;
        this.stopMusic = null;
        this.stopBackground = null;
        // Stops following the pause (core/pause.js), on the TV and the phones.
        this.stopPause = null;
    }

    /** The seat this session holds, as saved on this device (players only). */
    get seat() {
        return this.role === 'player' ? {roomCode: this.roomCode, playerId: this.playerId, playerToken: this.playerToken} : null;
    }

    /** Forgets what this device saved to come back to this room: a player's seat, or the TV's room. */
    forgetSaved() {
        if (this.seat) credentials.clear(this.seat);
        if (this.role === 'host') hostSeat.clear({roomCode: this.roomCode, hostToken: this.hostToken});
    }

    /**
     * Connects and joins the room. Resolves once `state`, `roster` and `you` are filled in. A connection that cannot be
     * made yet (no network, the server restarting) is retried until it works; it rejects only if the server refuses
     * the seat for good (the session then goes back to the menu by itself) or the session is closed.
     */
    connect() {
        if (this.firstJoin) return this.firstJoin.promise;
        let resolve, reject;
        const promise = new Promise((res, rej) => { resolve = res; reject = rej; });
        this.firstJoin = {promise, resolve, reject};
        // Callers check whether they are still on screen; a rejection they no longer care about is not an error.
        promise.catch(() => {});

        this.reconnector = createReconnector({
            attempt: () => this.attemptJoin(),
            definitive: err => FINAL_JOIN_ERRORS.has(hubErrorMessage(err)),
            onStatus: status => {
                if (status === 'connected') this.setLink('online');
                else if (this.link !== 'connecting') this.setLink('reconnecting');
                // The first join keeps failing (the server is not up yet): say so, instead of showing nothing.
                else if (status === 'retrying' && !this.closed) showLinkBanner(CONNECTING);
            },
            onGiveUp: err => this.giveUp(err),
        });
        this.watchNetwork();
        this.reconnector.request();
        return promise;
    }

    /** One try at getting back in: start the connection if needed, join, and apply what the server says. */
    async attemptJoin() {
        if (this.closed) return;
        if (!this.connection) this.connection = this.buildConnection();
        const connection = this.connection;
        try {
            if (connection.state !== HubConnectionState.Connected) {
                if (connection.state !== HubConnectionState.Disconnected) await connection.stop();
                await connection.start();
            }
            const result = this.role === 'host'
                ? await connection.invoke('JoinAsHost', this.roomCode, this.hostToken)
                : await connection.invoke('JoinAsPlayer', this.roomCode, this.playerId, this.playerToken);
            if (this.closed || connection !== this.connection) return;
            this.applyJoin(result);
            this.joined = true;
            this.touchSeat();
            this.firstJoin?.resolve();
        } catch (err) {
            // Start clean next time; a stopped connection can be started again.
            if (connection === this.connection) await connection.stop().catch(() => {});
            throw err;
        }
    }

    buildConnection() {
        const connection = buildGameHub({
            onclose: () => this.lost(connection),
            on: {
                StateChanged: state => this.setState(state),
                RosterChanged: roster => this.setRoster(roster),
                RoomChanged: room => this.setRoom(room),
                Secret: secret => this.setSecret(secret),
                Typing: ({playerId, typing}) => this.setTypingFor(playerId, typing),
                ChatMessage: message => {
                    this.transcript.push(message);
                    this.setTypingFor(message.playerId, false);
                    this.emit('chat', message);
                },
                RoomClosed: reason => this.onRoomClosed(reason),
                SeatTaken: () => this.onSeatTaken(),
                GameError: message => {
                    this.gameError = message;
                    this.emit('gameError', message);
                },
                Progress: progress => this.setProgress(progress),
                YourTurn: yours => this.setYours(yours),
            },
        });
        return connection;
    }

    /** The connection dropped. Keep the seat and get back in; screens show the banner meanwhile. */
    lost(connection) {
        if (this.closed || connection !== this.connection) return;
        // While a join attempt is running, its own failure schedules the next one.
        if (!this.joined) return;
        this.joined = false;
        this.setLink('reconnecting');
        this.reconnector?.request();
    }

    setLink(link) {
        if (this.link === link || this.closed) return;
        this.link = link;
        if (link === 'reconnecting') showLinkBanner(RECONNECTING);
        else hideLinkBanner();
        this.emit('link', link);
    }

    /** The network coming back or the page being shown again is a good moment to try at once. */
    watchNetwork() {
        if (typeof window === 'undefined') return;
        const retry = () => {
            if (!this.joined && !this.closed) this.reconnector?.request();
        };
        const visible = () => {
            if (document.visibilityState === 'visible') retry();
        };
        // A closing tab lets go of the seat, so the site opened again gets straight back in (a refresh keeps its tab id).
        const letGo = () => {
            if (this.seat) credentials.letGo(this.seat);
        };
        window.addEventListener('online', retry);
        window.addEventListener('pagehide', letGo);
        document.addEventListener('visibilitychange', visible);
        const touch = this.role === 'player' ? setInterval(() => this.touchSeat(), TOUCH_MS) : null;
        this.unwatch = () => {
            window.removeEventListener('online', retry);
            window.removeEventListener('pagehide', letGo);
            document.removeEventListener('visibilitychange', visible);
            clearInterval(touch);
        };
    }

    /** Marks this player's saved seat as in use by this tab, so it does not expire and no other tab takes it. */
    touchSeat() {
        if (this.joined && this.seat) credentials.touch(this.seat);
    }

    /** The server refused the seat for good (the room is gone, the seat was cleared). */
    giveUp(err) {
        this.firstJoin?.reject(err);
        if (this.closed) return;
        const game = this.game;
        const notice = FINAL_JOIN_ERRORS.get(hubErrorMessage(err));
        this.forgetSaved();
        closeSession(game, this);
        backToMenu(game, notice);
    }

    /** This seat was opened on another screen, which now plays it. Stop here, but keep the seat (it is theirs now). */
    onSeatTaken() {
        if (this.closed) return;
        const game = this.game;
        closeSession(game, this);
        backToMenu(game, "You're playing on another screen now.");
    }

    /**
     * The TV quit, or nobody was left, so the room is gone. Everyone else is told goodbye on the menu;
     * whoever quit already left on their own.
     */
    onRoomClosed(reason) {
        if (this.closed) return;
        const game = this.game;
        this.forgetSaved();
        closeSession(game, this);
        // `abandoned`: nobody was connected for a long while (the server's RoomSweeper), so the room was closed.
        const who = reason === 'abandoned' ? 'Everyone had left' : 'The host has left';
        backToMenu(game, `${who}, so the game is over.
Thanks for playing. Goodbye!`);
    }

    /**
     * Connects and starts following the game, once per session: the screens that open a session (Host, PlayerLobby)
     * call it on every visit. Resolves false when the session closed or the seat is gone for good (the session has then
     * gone back to the menu by itself), true otherwise. A later call does not wait for the first join: check `joined`.
     */
    async open() {
        if (this.firstJoin) return !this.closed;
        try {
            await this.connect();
        } catch {
            return false;
        }
        // The screen may have been left while connecting; the session still moves with the game.
        if (this.closed) return false;
        this.attachDirector();
        return true;
    }

    /** Starts moving the screen along with the game. Call once, after connect() (open() does both). */
    attachDirector() {
        this.director?.stop();
        // Before the director: it can create the next screen inside the same event, and that screen's line must survive.
        if (this.role === 'host') {
            this.stopNarration?.();
            this.stopNarration = followNarration(this.game, this);
        }
        this.director = new GameDirector(this.game, this, this.lobbyKey);
        this.director.start();
        this.stopPause?.();
        this.stopPause = followPause(this.game, this);
        // The TV shows a banner whenever someone drops, on every screen (see scenes/host/overlays/PresenceToast).
        if (this.role === 'host') {
            this.game.scene.run('PresenceToast');
            // Music plays on the TV only, and follows the stage.
            this.stopMusic?.();
            this.stopMusic = followStageMusic(this.game, this);
            // The TV keeps playing (and acknowledging) when its window is not in front (see core/background.js).
            this.stopBackground?.();
            this.stopBackground = keepRunning(this.game);
        }
    }

    /**
     * Applies a join result (the first join, or a reconnect). It is one consistent snapshot from the server; if a newer
     * state already arrived by broadcast, the snapshot's older state, roster and unmasked list are not applied.
     */
    applyJoin(result) {
        // The server's clock minus ours, so deadlines can be shown correctly even if the device clock is off.
        this.clockOffsetMs = result.serverTimeUtcMs - Date.now();
        const fresh = !this.state || (result.state?.seq ?? 0) >= (this.state.seq ?? 0);
        this.you = result.you;
        this.youKey = result.youKey ?? null;
        this.joinYours = newerYours(this.joinYours, result.yours, result.state?.stageSeq);
        const hadChat = this.transcript.length > 0;
        this.transcript = result.transcript ?? [];
        // The server sends the chat of the game it is playing now.
        this.transcriptGameId = result.state?.gameId ?? null;
        if (hadChat) this.emit('transcript', this.transcript);
        if (fresh) {
            // Bots already found out before this client (re)joined, exactly as of the snapshot's state.
            this.unmasked = new Set(result.unmasked ?? []);
            const previous = this.roster;
            this.roster = result.roster;
            this.emit('roster', this.roster);
            this.emitPresence(previous, this.roster);
        }
        if (result.room) this.setRoom(result.room);
        if (fresh && (!this.state || result.state.seq > this.state.seq)) this.setState(result.state);
        if (result.progress) this.setProgress(result.progress);
        // The screen that stayed open through a reconnect hears it here.
        if (this.joinYours) this.emit('yours', this.joinYours);
        // A refreshed phone is told its secret again; the card is not shown twice.
        this.setSecret(result.secret ?? null, {seen: !!result.secret && this.secret?.kind === result.secret.kind && this.secretSeen});
    }

    /** What this player already did in the current stage ({submitted, choice, answers}), or null. Only for this stage. */
    yours() {
        const mine = this.joinYours;
        return mine && this.state && mine.stageSeq === this.state.stageSeq ? mine : null;
    }

    /** The server told only this player what is theirs in the stage that just began (it sends the state first). */
    setYours(yours) {
        this.joinYours = yours;
        this.emit('yours', yours);
    }

    /** How many have answered, for the current stage only (a count for another stage is never shown). */
    setProgress(progress) {
        if (!acceptsProgress(this.state, progress)) return;
        this.progress = progress;
        if (!this.state || progress.stageSeq === this.state.stageSeq) this.emit('progress', progress);
    }

    setSecret(secret, {seen = false} = {}) {
        this.secret = secret;
        this.secretSeen = seen;
        this.emit('secret', secret);
    }

    /** Back in the lobby: nothing of the night that ended carries over to the next one on this session. */
    resetForLobby() {
        // A new game gets a new seating order, and nobody has been found out yet.
        this.seatOrder = null;
        this.unmasked.clear();
        this.secret = null;
        this.secretSeen = false;
        this.transcript = [];
        // The game the transcript belongs to (see setState).
        this.transcriptGameId = null;
        this.joinYours = null;
        this.clearTyping();
    }

    setRoom(room) {
        this.room = room;
        this.emit('room', room);
    }

    setState(state) {
        // Never step back: a state the screen is already past (or already showing) is dropped.
        if (!acceptsState(this.state, state)) return;
        if (this.state?.stage !== state.stage) this.clearTyping();
        // Each game has its own chat, so one game's lines never show up in the next.
        if (state.gameId && state.gameId !== this.transcriptGameId) {
            const hadChat = this.transcript.length > 0;
            this.transcript = [];
            this.transcriptGameId = state.gameId;
            if (hadChat) this.emit('transcript', this.transcript);
        }
        // A game is on again (a new try after a failed start), so the old failure no longer applies.
        if (state.stage !== 'Lobby') this.gameError = null;
        const newStage = this.state?.stageSeq !== state.stageSeq;
        // The time spent paused is not time into the stage.
        if (state.pausedAtUtcMs != null) this.pausedSince ??= Date.now();
        else if (this.pausedSince !== null) {
            if (this.stageSeenAt !== null) this.stageSeenAt += Date.now() - this.pausedSince;
            this.pausedSince = null;
        }
        this.state = state;
        if (newStage) this.stageSeenAt = this.joined ? Date.now() : null;
        // A count that arrived for this stage before the state did is kept.
        if (newStage && this.progress.stageSeq !== state.stageSeq) this.progress = {stageSeq: state.stageSeq, done: 0, total: 0};

        if (state.stage === 'Lobby') this.resetForLobby();
        // The server lists every bot revealed so far on each state, starting with the state that announces it.
        state.unmasked?.forEach(id => this.unmasked.add(id));

        this.emit('state', state);
    }

    /**
     * Which image to draw for a player: their character, or, once they have been found out as a bot, a robot.
     * Until then a bot looks exactly like a human (the server never tells us), which is the point of the game.
     * `player` can be a roster entry ({id}) or a chat message ({playerId}).
     */
    spriteKey(player) {
        const id = player.id ?? player.playerId;
        return this.unmasked.has(id) ? robotFor(id, ROBOT_KEYS) : player.characterId;
    }

    /**
     * Everyone in the room in a random order that stays the same for the whole game, so the characters keep
     * their seats from screen to screen. (The roster itself is sorted by alias, which would be the same every game.)
     */
    seatedRoster() {
        const byId = new Map(this.roster.map(player => [player.id, player]));
        this.seatOrder = (this.seatOrder ?? []).filter(id => byId.has(id));

        const seated = new Set(this.seatOrder);
        const newcomers = this.roster.filter(player => !seated.has(player.id)).map(player => player.id);
        this.seatOrder.push(...Phaser.Utils.Array.Shuffle(newcomers));

        return this.seatOrder.map(id => byId.get(id));
    }

    setRoster(roster) {
        const previous = this.roster;
        this.roster = roster;
        // The player's own entry carries whether they are still in the game (see mergeYou).
        this.you = mergeYou(this.you, this.youKey, roster);
        this.emit('roster', roster);
        this.emitPresence(previous, roster);
    }

    /** Tells listeners who dropped, came back, or was cleared between two rosters. */
    emitPresence(previous, roster) {
        presenceChanges(previous, roster).forEach(change => this.emit('presence', change));
    }

    /**
     * Marks a player as typing (or not) and emits 'typing' with the Set of player ids. The server only says when someone
     * starts and stops, so a flag that is never cleared (a phone that went away) expires on its own.
     */
    setTypingFor(playerId, typing) {
        clearTimeout(this.typing.get(playerId));
        const had = this.typing.has(playerId);
        if (typing) this.typing.set(playerId, setTimeout(() => this.setTypingFor(playerId, false), TYPING_EXPIRY_MS));
        else this.typing.delete(playerId);
        if (had !== typing) this.emit('typing', new Set(this.typing.keys()));
    }

    clearTyping() {
        if (this.typing.size === 0) return;
        this.typing.forEach(timer => clearTimeout(timer));
        this.typing.clear();
        this.emit('typing', new Set());
    }

    /** Tells the room this player started or stopped typing. Best effort: a failure just means no indicator. */
    reportTyping(typing) {
        this.act('chat.typing', {typing}).catch(() => {});
    }

    /**
     * Sends a game action (the hub's Act) for the game and stage entry this client shows. Resolves when the server took
     * it; rejects with the server's words when it refused (as an Error, so hubErrorMessage reads it like invoke's, with
     * the refusal's `code`, such as 'Stale' or 'SeatTaken', on it), and at once while the connection is down. A game's
     * own api.js names its actions.
     */
    async act(action, payload = {}) {
        const state = this.state;
        const result = await this.invoke('Act', {gameId: state?.gameId ?? '', stageSeq: state?.stageSeq ?? 0, action, payload});
        if (!result?.ok) throw Object.assign(new Error(result?.message ?? 'That did not work.'), {code: result?.code ?? null});
    }

    /**
     * Calls a hub method. Rejects with the server's message if it refuses (see hubErrorMessage), and at once while the
     * connection is down: nothing is queued to be sent later, so nothing can arrive twice.
     */
    invoke(method, ...args) {
        if (!this.connection || !this.joined) return Promise.reject(new Error(this.closed ? 'Not connected.' : RECONNECTING));
        return this.connection.invoke(method, ...args);
    }

    /** The server's current time in ms (our clock plus the offset). */
    serverNow() {
        return Date.now() + this.clockOffsetMs;
    }

    /** Milliseconds left in the current stage, or null if the stage has no deadline. */
    msLeft() {
        const ends = this.state?.endsAtUtcMs;
        return ends == null ? null : Math.max(0, ends - (this.state.pausedAtUtcMs ?? this.serverNow()));
    }

    /** Whether the TV has paused the game (see core/pause.js). */
    get paused() {
        return this.state?.pausedAtUtcMs != null;
    }

    /** The TV pauses or resumes the game for everyone. */
    setPaused(paused) {
        return this.invoke('SetPaused', paused);
    }

    /** Milliseconds since the current stage began, or null when this client joined in the middle and cannot know. */
    msIntoStage() {
        return this.stageSeenAt === null ? null : Math.max(0, (this.pausedSince ?? Date.now()) - this.stageSeenAt);
    }

    /** True when this player has been voted out and can only watch. */
    get spectating() {
        return this.role === 'player' && this.you != null && !this.you.alive;
    }

    close() {
        if (this.closed) return;
        this.closed = true;
        this.joined = false;
        this.reconnector?.stop();
        this.unwatch?.();
        hideLinkBanner();
        this.firstJoin?.reject(new Error('Closed.'));
        this.typing.forEach(timer => clearTimeout(timer));
        this.typing.clear();
        this.director?.stop();
        this.stopPause?.();
        if (this.role === 'host') {
            this.game.scene.stop('PresenceToast');
            this.stopMusic?.();
            getMusic(this.game).stop(400);
            this.stopNarration?.();
            this.stopBackground?.();
        }
        const connection = this.connection;
        this.connection = null;
        connection?.stop();
        this.removeAllListeners();
    }
}

export function getSession(scene) {
    return scene.game.registry.get(REGISTRY_KEY) ?? null;
}

/** Makes `session` the current one, closing any session left over from before. */
export function setSession(game, session) {
    closeSession(game);
    game.registry.set(REGISTRY_KEY, session);
}

/** Closes the current session, or only `which` (a newer session that replaced it is left alone). */
function closeSession(game, which = null) {
    const session = game.registry.get(REGISTRY_KEY);
    if (which && session !== which) {
        which.close();
        return;
    }
    if (!session) return;
    game.registry.remove(REGISTRY_KEY);
    session.close();
}

/** Stops every scene and opens the main menu, with a one-time `notice` on it. */
function backToMenu(game, notice) {
    if (notice) game.registry.set(MENU_NOTICE_KEY, notice);
    game.scene.getScenes(true).forEach(scene => game.scene.stop(scene.scene.key));
    game.scene.start('MainMenu');
}

/** Remember a player's seat on this device, so a refresh or a closed tab can rejoin it (see core/credentials.js). */
export function saveCredentials(seat) {
    credentials.save(seat);
}

/** The room this TV tab hosts, saved so a refresh goes back into it (see core/hostSeat.js), or null. */
export function loadHostSeat() {
    return hostSeat.load();
}

/** Remembers the room this TV tab hosts. */
export function saveHostSeat(seat) {
    hostSeat.save(seat);
}

/** The saved seat, if it has not expired and no other tab is playing it right now. */
export function loadCredentials() {
    const saved = credentials.load();
    return saved && !credentials.ownedElsewhere(saved) ? saved : null;
}

/** The seat this device quit during a game in `roomCode` (as typed), or any such seat; see core/credentials.js. */
export function leftSeat(roomCode = null) {
    return credentials.left(roomCode);
}

/** Forgets the seat quit in `roomCode`: that room is gone, so the join form must stop offering it. */
export function forgetLeftSeat(roomCode) {
    credentials.forgetLeft(roomCode);
}

/**
 * Leave the room and go back to the main menu. Safe to call twice (see core/leave.js). In a game the server keeps the
 * seat (the player is only away), so it is kept aside: joining that room again goes back into it.
 */
export function leaveToMenu(scene) {
    const game = scene.game;
    return leaveSession(getSession(scene), {
        stopReconnecting: session => session.reconnector?.stop(),
        invoke: (session, method) => session.invoke(method),
        close: session => closeSession(game, session),
        clear: session => {
            if (session.role === 'host') session.forgetSaved();
            if (!session.seat) return;
            credentials.clear(session.seat);
            if (session.state && session.state.stage !== 'Lobby') credentials.keepLeft(session.seat);
        },
        toMenu: () => backToMenu(game, null),
        wait: ms => new Promise(resolve => setTimeout(resolve, ms)),
    });
}
