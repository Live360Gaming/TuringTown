// The TV's pause (ESC), on every screen in the room. The server stops the game's clock and says so in the state
// (`pausedAtUtcMs`); this holds everything the clients run themselves: the screen's timers and animations on the TV and the
// phones, and on the TV the music, the sounds and the voices. Then it covers the screen, so nothing can be pressed.
import {pauseVoices} from './narration/index.js';
import {hidePauseCover, showPauseCover} from './ui/PauseCover.js';

/** UiAudit pauses the game to take its pictures of the screens, so its pages keep showing them (`?audit`; `&pause` to see the pause). */
function screensHeldByAudit() {
    const query = new URLSearchParams(window.location.search);
    return query.has('audit') && !query.has('pause');
}

/** Follows the session's pause. Returns a function that stops following and lets everything go on. */
export function followPause(game, session) {
    if (screensHeldByAudit()) return () => {};
    const tv = session.role === 'host';
    let paused = false;
    let held = null;

    // A screen opened while the game is paused (a refreshed phone) starts first and is held on the next step.
    const holdScreen = () => {
        const key = session.director?.current;
        if (!paused || held === key || !game.scene.isActive(key)) return;
        game.scene.pause(key);
        held = key;
    };
    const playSound = key => {
        if (game.cache.audio.exists(key)) game.sound.play(key, {volume: 0.7});
    };

    const pause = () => {
        paused = true;
        if (tv) {
            game.sound.pauseAll();
            pauseVoices(game, true);
            playSound('pause_sfx');
            game.scene.run('Paused');
            game.scene.bringToTop('Paused');
        } else {
            document.activeElement?.blur?.();
            showPauseCover();
        }
        holdScreen();
    };
    const resume = () => {
        paused = false;
        if (tv) {
            game.scene.stop('QuitConfirm');
            game.scene.stop('Paused');
            game.sound.resumeAll();
            pauseVoices(game, false);
        } else hidePauseCover();
        if (held && game.scene.isPaused(held)) game.scene.resume(held);
        held = null;
    };

    const onState = () => {
        if (session.paused === paused) return;
        if (!paused) pause();
        else {
            resume();
            if (tv) playSound('resume_sfx');
        }
    };
    session.on('state', onState);
    game.events.on('step', holdScreen);
    onState();
    return () => {
        session.off('state', onState);
        game.events.off('step', holdScreen);
        if (paused) resume();
    };
}
