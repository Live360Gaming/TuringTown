// Text read aloud while a game runs (Shout Out's questions): a clip the server made for this moment (see
// docs/narration.md, Speech:Provider), fetched from /api/speech/<id>. TV only. Like the recorded lines it ducks the music
// and follows the host volume; unlike them it is not in the cache, so it plays through an <audio> element. This file is
// the rules only; index.js (playSpeech) wires it to the browser and the music, as it does NarrationService.

export class LiveSpeech {
    /**
     * @param deps {create(id, volume) -> {play() -> Promise, onEnd(callback), stop()}, volume() -> 0..1, duck(on),
     *              duckLead() -> ms until the music is down, setTimeout}
     */
    constructor(deps) {
        this.deps = deps;
        // The clip last played: a redrawn screen brings the same id back, and must not say it again.
        this.lastSaid = null;
        this.current = null;
    }

    /** Plays clip `id` once (a redrawn screen does not say it again). Returns a function that stops it. */
    play(id) {
        if (!id || id === this.lastSaid) return () => {};
        this.lastSaid = id;
        this.stop();

        const clip = this.deps.create(id, this.deps.volume());
        const end = () => {
            if (this.current !== clip) return;
            this.current = null;
            this.deps.duck(false);
        };
        this.current = clip;
        clip.onEnd(end);
        this.deps.duck(true);
        // Blocked (the TV was never clicked) or failed: the words are on screen anyway.
        this.deps.setTimeout(() => {
            if (this.current === clip) clip.play().catch(end);
        }, this.deps.duckLead());
        return () => {
            if (this.current === clip) this.stop();
        };
    }

    /** Holds the clip where it is while the game is paused, or lets it go on. */
    setPaused(paused) {
        this.current?.hold?.(paused);
    }

    stop() {
        if (!this.current) return;
        const clip = this.current;
        this.current = null;
        clip.stop();
        this.deps.duck(false);
    }
}
