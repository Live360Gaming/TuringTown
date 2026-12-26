// Moves the screen along as the server moves the game from stage to stage.
//
// There is no registry: a stage's scene is found by name, `<GameId><Role><Stage>`, for example
// "TuringTownHostLineup" or "TuringTownPlayerWriting". A game just has to register scenes with those keys.
// The lobby is the one screen that is not part of a game, so its key is given when the director is created.

const pascal = id => id.split('-').map(part => part.charAt(0).toUpperCase() + part.slice(1)).join('');

/** A banner for a page too old to show what the server asks for. Shown once. */
function showOutOfDate() {
    if (document.getElementById('tt-out-of-date')) return;
    const banner = document.createElement('div');
    banner.id = 'tt-out-of-date';
    banner.className = 'tt-link-banner';
    banner.setAttribute('role', 'alert');
    banner.textContent = 'This screen is out of date. Please reload the page.';
    document.body.append(banner);
}

export class GameDirector {
    /**
     * @param game     the Phaser game
     * @param session  the GameSession whose `state` events drive the screens
     * @param lobbyKey scene to show while the room is in the Lobby stage ('Host' or 'PlayerLobby')
     */
    constructor(game, session, lobbyKey) {
        this.game = game;
        this.session = session;
        this.lobbyKey = lobbyKey;
        // The screen that started the session is the lobby.
        this.current = lobbyKey;
        // The stage entry it was started for.
        this.stageSeq = undefined;
    }

    start() {
        this.session.on('state', this.onState, this);
        // The session may already be past the lobby (a phone that refreshed mid-game).
        if (this.session.state) this.onState(this.session.state);
    }

    stop() {
        this.session.off('state', this.onState, this);
    }

    sceneKeyFor(state) {
        if (state.stage === 'Lobby') return this.lobbyKey;
        return `${pascal(state.gameId)}${pascal(this.session.role)}${state.stage}`;
    }

    onState(state) {
        const key = this.sceneKeyFor(state);
        const scene = this.game.scene.getScene(key);
        if (key === this.current) {
            // Same screen. Within one stage entry (a tutorial step, a pause) it keeps itself up to date from the session's
            // events. The same stage entered again (the next round, when this client missed the screens between) starts it
            // afresh, unless the screen says it spans its stage's entries (`spansEntries`). The lobby never restarts.
            if (state.stageSeq === this.stageSeq || state.stage === 'Lobby' || scene?.spansEntries) {
                this.stageSeq = state.stageSeq;
                return;
            }
        } else if (!scene) {
            console.warn(`No scene "${key}" for stage ${state.stage}`);
            showOutOfDate();
            return;
        }

        const previous = this.current;
        this.current = key;
        this.stageSeq = state.stageSeq;
        this.game.scene.stop(previous);
        // Always with fresh data: Phaser keeps a scene's last data when started without any, so the lobby would see
        // the join data of its first visit again (and open a second connection).
        this.game.scene.start(key, {});
    }
}
