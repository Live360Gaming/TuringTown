// Text read aloud while a game runs (Shout Out's questions): a clip the server made for this moment (see
// docs/narration.md, Speech:Provider), fetched from /api/speech/<id>. TV only. Like the recorded lines it ducks the music
// and follows the host volume; unlike them it is not in the cache, so it plays through an <audio> element.
import {serverBase} from '../network.js';
import {AUDIO_MIX, getMusic} from '../music.js';

const DUCK_OWNER = 'speech';
// The clip last played: a redrawn screen brings the same id back, and must not say it again.
let lastSaid = null;
let current = null;

/** Plays clip `id` once (a redrawn screen does not say it again). Returns a function that stops it. */
export function playSpeech(game, id) {
    if (!id || id === lastSaid) return () => {};
    lastSaid = id;
    stopSpeech(game);

    const audio = new Audio(`${serverBase()}/api/speech/${encodeURIComponent(id)}`);
    audio.volume = Math.min(1, Math.max(0, (game.sound.mute ? 0 : game.sound.volume) * AUDIO_MIX.narrationVolume));
    const music = getMusic(game);
    const end = () => {
        if (current !== audio) return;
        current = null;
        music.duck(false, DUCK_OWNER);
    };
    current = audio;
    audio.addEventListener('ended', end);
    audio.addEventListener('error', end);
    music.duck(true, DUCK_OWNER);
    // Blocked (the TV was never clicked) or failed: the words are on screen anyway.
    window.setTimeout(() => {
        if (current === audio) audio.play().catch(end);
    }, music.msUntilDucked());
    return () => {
        if (current === audio) stopSpeech(game);
    };
}

function stopSpeech(game) {
    if (!current) return;
    const audio = current;
    current = null;
    audio.pause();
    audio.removeAttribute('src');
    getMusic(game).duck(false, DUCK_OWNER);
}
