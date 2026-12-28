// The TV's narrator: one NarrationService per Phaser game, wired to Phaser's sound system and the music. Phaser's master
// volume (core/hostSettings.js) scales it like every other sound. Only the host uses it; phones never load narration.
import {audioKey, narrationEntry} from '../../narration/registry.js';
import {AUDIO_MIX, getMusic} from '../music.js';
import {scopeFor} from './scopes.js';
import {gameFor} from '../../minigames/games.js';
import {NarrationService} from './service.js';
import {LiveSpeech} from './live.js';
import {serverBase} from '../network.js';
import {createPausableTimers} from '../pausableTimers.js';
import {nightCues} from '../cues.js';

const REGISTRY_KEY = 'narration';
const DUCK_OWNER = 'narration';
const SPEECH_KEY = 'liveSpeech';
const SPEECH_DUCK_OWNER = 'speech';

// The voices' own timers (the gap between lines, a line's safety limit), which a paused game holds.
const timers = createPausableTimers();

/** Holds the voices' timers and the clip being read while the game is paused. Recorded lines stop with the game's sounds. */
export function pauseVoices(game, paused) {
    if (paused) timers.pause();
    else timers.resume();
    game.registry.get(SPEECH_KEY)?.setPaused(paused);
}

export function getNarration(game) {
    let narration = game.registry.get(REGISTRY_KEY);
    if (!narration) {
        narration = new NarrationService({
            exists: key => game.cache.audio.exists(audioKey(key)),
            // Browsers block audio until the page has been clicked; Phaser unlocks on the host's first click.
            isLocked: () => !!game.sound.locked,
            durationMs: key => narrationEntry(key).durationMs,
            create: (key, volume) => {
                const sound = game.sound.add(audioKey(key), {volume: volume * AUDIO_MIX.narrationVolume});
                return {
                    play: onEnd => {
                        sound.once('complete', onEnd);
                        return sound.play();
                    },
                    setVolume: value => sound.setVolume(value * AUDIO_MIX.narrationVolume),
                    dispose: () => {
                        sound.stop();
                        sound.destroy();
                    },
                };
            },
            duck: on => getMusic(game).duck(on, DUCK_OWNER),
            duckLead: () => getMusic(game).msUntilDucked(),
            setTimeout: timers.set,
            clearTimeout: timers.clear,
            gapMs: AUDIO_MIX.narrationGapMs,
            // Keys only, never anything about players.
            log: (event, key) => console.debug(`narration: ${event} ${key}`),
        });
        game.registry.set(REGISTRY_KEY, narration);
    }
    return narration;
}

/** Plays the server's speech clip `id` once (see live.js). Returns a function that stops it. */
export function playSpeech(game, id) {
    let speech = game.registry.get(SPEECH_KEY);
    if (!speech) {
        speech = new LiveSpeech({
            create: (clipId, volume) => {
                const audio = new Audio(`${serverBase()}/api/speech/${encodeURIComponent(clipId)}`);
                audio.volume = volume;
                return {
                    play: () => audio.play(),
                    onEnd: callback => {
                        audio.addEventListener('ended', callback);
                        audio.addEventListener('error', callback);
                    },
                    hold: paused => {
                        if (paused) audio.pause();
                        else if (audio.currentTime > 0) audio.play().catch(() => {});
                    },
                    stop: () => {
                        audio.pause();
                        audio.removeAttribute('src');
                        // Without a load() the element keeps the clip it had buffered (and may keep downloading it).
                        audio.load();
                    },
                };
            },
            volume: () => Math.min(1, Math.max(0, (game.sound.mute ? 0 : game.sound.volume) * AUDIO_MIX.narrationVolume)),
            duck: on => getMusic(game).duck(on, SPEECH_DUCK_OWNER),
            duckLead: () => getMusic(game).msUntilDucked(),
            setTimeout: timers.set,
        });
        game.registry.set(SPEECH_KEY, speech);
    }
    return speech.play(id);
}

/** Whether anyone is talking: a recorded line (or one waiting) or a clip read aloud. */
export const someoneSpeaks = game => getNarration(game).busy || !!game.registry.get(SPEECH_KEY)?.current;

/** Stops stale lines as the server moves the game on. Returns a function that stops following and goes quiet. */
export function followNarration(game, session) {
    const narration = getNarration(game);
    const onState = state => {
        narration.enterScope(scopeFor(state, gameFor(state?.gameId)?.narrationScope));
        // The night is over (or has not begun): the next one teaches out loud again.
        if (state?.stage === 'Lobby') nightCues().forget();
    };
    session.on('state', onState);
    if (session.state) onState(session.state);
    return () => {
        session.off('state', onState);
        narration.reset();
    };
}
