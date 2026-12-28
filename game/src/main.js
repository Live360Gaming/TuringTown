import {ensureLatestBuild} from './core/version.js';
import { Boot } from './scenes/boot/Boot.js';
import { Preloader } from "./scenes/boot/Preloader.js";
import { Game } from 'phaser';
import { MainMenu } from "./scenes/menu/MainMenu.js";
import * as Phaser from 'phaser';
import {PLAYER_HEIGHT, PLAYER_WIDTH} from "./constants.js";
import {Host} from "./scenes/host/Host.js";
import {Player} from "./scenes/player/Player.js";
import {PlayerLobby} from "./scenes/player/PlayerLobby.js";
import {HostSettings} from "./scenes/host/overlays/HostSettings.js";
import {QuitConfirm} from "./scenes/host/overlays/QuitConfirm.js";
import {Paused} from "./scenes/host/overlays/Paused.js";
import {PresenceToast} from "./scenes/host/overlays/PresenceToast.js";
import {installTextDefaults} from "./core/theme.js";
import {loadSeason} from "./core/season.js";

installTextDefaults(Phaser);

// Every game's scenes (minigames/<id>/index.js, its SCENES), found by folder: adding a game changes nothing here.
const GAME_SCENES = Object.values(import.meta.glob('./minigames/*/index.js', {eager: true})).flatMap(module => module.SCENES);

const config = {
    type: Phaser.AUTO,
    // Start with PLAYER size
    width: PLAYER_WIDTH,
    height: PLAYER_HEIGHT,
    parent: 'game-container',
    // Lets scenes use real HTML elements (e.g. the room code input)
    dom: {createContainer: true},
    backgroundColor: 'black',
    // Boot, loading and menu screens fill the whole window; Host switches to a fixed 16:9 FIT.
    scale: {
        mode: Phaser.Scale.RESIZE,
        autoCenter: Phaser.Scale.CENTER_BOTH
    },
    scene: [
        Boot,
        Preloader,
        MainMenu,
        Host,
        Player,
        PlayerLobby,
        // The night's own screens (Planning, Scoreboard, Finale) and each game's screens, one per stage; the director
        // starts them as the server moves the night along.
        ...GAME_SCENES,
        // Overlays come after Host so they draw on top of it.
        HostSettings,
        // Under QuitConfirm, which opens from it.
        Paused,
        QuitConfirm,
        // Last, so the disconnect banners draw above every host screen and overlay.
        PresenceToast,
    ]
};

// The server picks the season before any art is loaded (fast fallback to the normal look if it does not answer). The
// build check runs alongside it: when it reloads the page it never resolves, and the season's answer is simply dropped.
export default Promise.all([ensureLatestBuild(), loadSeason()]).then(() => {
    const game = new Game(config);
    // The UI audit tool (tools/UiAudit) reads the running game through this, only on a page opened with ?audit.
    if (new URLSearchParams(window.location.search).has('audit')) window.__ttAudit = Object.freeze({game});
    return game;
});
