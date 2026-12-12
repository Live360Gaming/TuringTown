import {NARRATION_FILES} from '../narration/registry.js';

// Background music for the TV: one track at a time, crossfaded, never restarted by a repeat request.
//
// There is one MusicPlayer per Phaser game (getMusic). It is not tied to a scene, so a track keeps playing while the
// director switches screens. Fades run on the game's step, so they pause with the game when the tab is hidden.
// Every track is still scaled by Phaser's master volume (core/hostSettings.js), so the host's slider applies at once.
//
// Only the host uses it (see GameSession.attachDirector); phones never play music.

const REGISTRY_KEY = 'music';
const DEFAULT_FADE_MS = 1500;

/**
 * The TV's mix for spoken narration (the tutorial announcer). Tune it here.
 *  - narrationVolume: the voice's own level (still scaled by the master volume).
 *  - duckFactor:      the music's level while anyone is speaking, as a share of its normal level (0.30 = 30%, about -10 dB).
 *  - duckDownMs / duckUpMs: how long the music takes to dip under the voice, and to come back after it.
 *  - narrationGapMs:  the pause after a line, before the next step or the next queued line.
 *  - spokenStepMinMs: the least time a spoken tutorial step or transition stays on screen, so a short line does not
 *                     flash past (a step is never longer than its own `durationMs` because of it).
 */
export const AUDIO_MIX = {
    narrationVolume: 1.0,
    duckFactor: 0.30,
    duckDownMs: 250,
    duckUpMs: 600,
    narrationGapMs: 650,
    spokenStepMinMs: 3500,
};

/**
 * One playing track. `level` is the fade position (0-1) and `duck` the ducking multiplier, both moved toward their
 * targets on every step; the sound's volume is `base * level * duck`. The duck is a multiplier on the track's own
 * level, never an absolute volume, so recovering always lands back on the configured level (and the master volume on
 * top of it is untouched).
 */
class Track {
    constructor(sound, base) {
        this.sound = sound;
        this.key = sound.key;
        this.base = base;
        this.level = 0;
        this.levelTarget = 0;
        this.levelRate = 0; // per ms
        this.duck = 1;
        this.duckTarget = 1;
    }

    fadeTo(target, ms) {
        this.levelTarget = target;
        this.levelRate = ms > 0 ? 1 / ms : Infinity;
    }

    step(delta) {
        this.level = approach(this.level, this.levelTarget, this.levelRate * delta);
        // Dip quickly under the voice and come back gently. The rate covers the whole duck range, so a dip that starts
        // while the music is still recovering simply turns around from where it is.
        const ms = this.duckTarget < this.duck ? AUDIO_MIX.duckDownMs : AUDIO_MIX.duckUpMs;
        const range = Math.max(0.01, 1 - AUDIO_MIX.duckFactor);
        this.duck = approach(this.duck, this.duckTarget, ms > 0 ? range / ms * delta : Infinity);
        // Steady most of the time: setting a sound's volume touches the audio graph, so only on a change.
        const volume = this.base * this.level * this.duck;
        if (volume !== this.volume) {
            this.volume = volume;
            this.sound.volume = volume;
        }
    }
}

const approach = (value, target, amount) =>
    value < target ? Math.min(target, value + amount) : Math.max(target, value - amount);

export class MusicPlayer {
    constructor(game) {
        this.game = game;
        /** The track that is (or is about to be) playing, kept after a one-shot ends so it is not replayed. */
        this.currentKey = null;
        this.current = null;
        this.outgoing = [];
        /** Who is asking for the music to duck (e.g. 'tutorial'). It ducks while anyone is, so requests never stack. */
        this.duckers = new Set();
        /** A track asked for before its audio finished loading: {key, options}. */
        this.pending = null;

        this.onStep = (_time, delta) => this.step(delta);
        this.onCacheAdd = (_cache, key) => {
            if (this.pending?.key === key) {
                const {options} = this.pending;
                this.pending = null;
                this.start(key, options);
            }
        };
        game.events.on('step', this.onStep);
        game.cache.audio.events.on('add', this.onCacheAdd);
    }

    /**
     * Plays `key`, crossfading from whatever is playing. Does nothing if `key` is already the current track, so it
     * is safe to call on every state update.
     * @param options {loop = true, volume = 1, fadeMs = 1500, fadeInMs = fadeMs}
     */
    play(key, options = {}) {
        if (key === this.currentKey) return;
        this.currentKey = key;
        this.pending = null;
        this.releaseCurrent(options.fadeMs ?? DEFAULT_FADE_MS);

        if (!this.game.cache.audio.exists(key)) {
            // Still loading (see Host): start it as soon as it arrives.
            this.pending = {key, options};
            return;
        }
        this.start(key, options);
    }

    /** Fades out whatever is playing. */
    stop(fadeMs = DEFAULT_FADE_MS) {
        this.currentKey = null;
        this.pending = null;
        this.releaseCurrent(fadeMs);
    }

    /**
     * Lowers the music to AUDIO_MIX.duckFactor of its level (under spoken narration), or lets it come back. `owner`
     * names who is asking: the music stays ducked until every owner has let go, and asking twice changes nothing.
     */
    duck(on, owner = 'default') {
        if (on) this.duckers.add(owner);
        else this.duckers.delete(owner);
        if (this.current) this.current.duckTarget = this.duckTarget();
    }

    /**
     * How long until the music is down under a voice: 0 when nothing is playing or the dip is done. Ask after duck(true).
     */
    msUntilDucked() {
        const track = this.current;
        if (!track || track.level <= 0 || track.duck <= track.duckTarget) return 0;
        const range = Math.max(0.01, 1 - AUDIO_MIX.duckFactor);
        return Math.ceil((track.duck - track.duckTarget) / range * AUDIO_MIX.duckDownMs);
    }

    get ducked() {
        return this.duckers.size > 0;
    }

    duckTarget() {
        return this.ducked ? AUDIO_MIX.duckFactor : 1;
    }

    destroy() {
        this.game.events.off('step', this.onStep);
        this.game.cache.audio.events.off('add', this.onCacheAdd);
        [this.current, ...this.outgoing].forEach(track => track?.sound.destroy());
        this.current = null;
        this.outgoing = [];
    }

    start(key, {loop = true, volume = 1, fadeMs = DEFAULT_FADE_MS, fadeInMs = fadeMs} = {}) {
        // Still fading out from a moment ago: bring it back instead of starting a second copy.
        let track = this.outgoing.find(t => t.key === key);
        if (track) {
            this.outgoing = this.outgoing.filter(t => t !== track);
            track.base = volume;
        } else {
            const sound = this.game.sound.add(key, {loop, volume: 0});
            track = new Track(sound, volume);
            // A track that starts while someone is speaking starts already low, rather than blaring and then dipping.
            track.duck = this.duckTarget();
            if (!loop) {
                // A one-shot frees itself when it ends but stays the current key, so it is not played again.
                sound.once('complete', () => {
                    if (this.current === track) this.current = null;
                    sound.destroy();
                });
            }
            sound.play();
        }
        track.duckTarget = this.duckTarget();
        track.fadeTo(1, fadeInMs);
        this.current = track;
    }

    releaseCurrent(fadeMs) {
        if (!this.current) return;
        this.current.fadeTo(0, fadeMs);
        this.outgoing.push(this.current);
        this.current = null;
    }

    step(delta) {
        this.current?.step(delta);
        for (const track of this.outgoing) track.step(delta);
        // Tracks that have faded out are gone for good.
        this.outgoing = this.outgoing.filter(track => {
            if (track.level > 0) return true;
            track.sound.destroy();
            return false;
        });
    }
}

/** The game's MusicPlayer, created on first use. */
export function getMusic(game) {
    let music = game.registry.get(REGISTRY_KEY);
    if (!music) {
        music = new MusicPlayer(game);
        game.registry.set(REGISTRY_KEY, music);
    }
    return music;
}

// The shared soundtrack (written for Turing Town, used by every game and the night): which file each track key is,
// and playing and loading them. Each game's music.js says which of these tracks goes with each of its stages.

/** Audio key -> file (under public/audio), whether it loops, and its level under the master volume. */
export const TRACKS = {
    tt_music_lobby: {file: 'turing-town/music/turingtown_lobby.mp3', loop: true, volume: 0.30},
    tt_music_questionnaire: {file: 'turing-town/music/turingtown_questionnaire.mp3', loop: true, volume: 0.22},
    tt_music_chat: {file: 'turing-town/music/turingtown_chat.mp3', loop: true, volume: 0.18},
    tt_music_victory: {file: 'turing-town/music/turingtown_victory.mp3', loop: false, volume: 0.45},
    tt_music_defeat: {file: 'turing-town/music/turingtown_defeat.mp3', loop: false, volume: 0.40},
};

/** The shared tracks by what they are for, so a game's music.js names a track and never an audio key. */
export const TRACK = {
    lobby: 'tt_music_lobby',
    questions: 'tt_music_questionnaire',
    chat: 'tt_music_chat',
    victory: 'tt_music_victory',
    defeat: 'tt_music_defeat',
};

export const LOBBY_TRACK = TRACK.lobby;

/**
 * A game's trackFor from a table: stage name -> a TRACK value, or a function of the state that returns one (or null).
 * A stage missing from the table is silent.
 */
export function stageTracks(table) {
    return state => {
        const track = Object.hasOwn(table, state?.stage ?? '') ? table[state.stage] : null;
        return (typeof track === 'function' ? track(state) : track) ?? null;
    };
}

/** Plays `key` with its settings from TRACKS. Result tracks fade in quickly over the outgoing music. */
export function playTrack(game, key) {
    const music = getMusic(game);
    const track = TRACKS[key];
    if (!track) {
        music.stop();
        return;
    }
    music.play(key, {loop: track.loop, volume: track.volume, fadeInMs: track.loop ? undefined : 300});
}

/**
 * Starts loading the tracks (the Preloader loads none, since phones never play music; the lobby track comes first), and
 * the tutorial's announcer lines. Safe to call again: only what is missing is loaded. A file that fails to load is
 * simply not played (the tutorial keeps its visual timing).
 */
export function loadStageMusic(scene) {
    const files = [...Object.entries(TRACKS).map(([key, {file}]) => [key, file]), ...Object.entries(NARRATION_FILES)];
    const missing = files.filter(([key]) => !scene.cache.audio.exists(key));
    if (missing.length === 0) return;
    scene.load.setPath('audio');
    missing.forEach(([key, file]) => scene.load.audio(key, file));
    scene.load.start();
}
