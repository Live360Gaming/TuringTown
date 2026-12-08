// Every game's GAME (minigames/<id>/game.js), found by folder, so adding a game changes nothing here. A GAME is what
// core needs to know about a game without loading its scenes:
//   id             the game id the server sends (state.gameId)
//   trackFor       (state) => the music track for a stage, or null for silence (see minigames/stageMusic.js)
//   narrationScope optional (state) => the part of the game a narration line belongs to, or null for the default
//                  (see core/narration/scopes.js)
//   showsSecret    optional (state) => false on the stages where a player's secret card is put away (core/stage/PlayerStage.js)
// The scenes are in the same folder's index.js (main.js finds those the same way). game-night is the night's own screens.

/** The id of the night's own screens (Planning, Scoreboard, Finale), the fallback for a state of no known game. */
export const NIGHT_ID = 'game-night';

export const GAMES = Object.values(import.meta.glob('./*/game.js', {eager: true})).map(module => module.GAME);

const BY_ID = new Map();
for (const game of GAMES) {
    if (BY_ID.has(game.id)) throw new Error(`Two games use the id "${game.id}"`);
    BY_ID.set(game.id, game);
}

/** The GAME for a game id, or null for an id this build does not know. */
export const gameFor = id => BY_ID.get(id) ?? null;
