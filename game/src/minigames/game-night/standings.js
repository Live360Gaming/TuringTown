import {HOST_CENTER_X} from '../../constants.js';
import {createAvatar} from '../../core/characters.js';
import {COLORS, HEX, textStyle} from '../../core/theme.js';
import {addNameplate} from '../../core/ui/Nameplate.js';
import {countUp, popIn} from '../../core/ui/motion.js';
import {staggerDelays} from '../../core/ui/motionMath.js';
import {addContinueButton} from './continue.js';

// Every row comes in the same way, top first (the public ranking), so the motion says nothing the order does not.
const ROW_IN_MS = 260;
const COUNT_MS = 700;

/**
 * A ranked list of players and their points on the TV: rank, avatar, name tag and points on a dark plate per row.
 * `standings` is [{playerId, alias, points}] in order. Players not in the roster any more are skipped. The rows come
 * in one after another and the points count up from 0. Returns the rows (one container each).
 */
export function drawStandings(scene, standings, {x, y, width, rowH = 58, max = 8}) {
    const byId = new Map(scene.session.roster.map(player => [player.id, player]));
    const shown = standings.slice(0, max);
    const delays = staggerDelays(shown.length, {step: 90, duration: ROW_IN_MS});

    return shown.map((standing, i) => {
        const player = byId.get(standing.playerId) ?? {id: standing.playerId, alias: standing.alias, color: COLORS.border, characterId: 'character_01'};
        const h = rowH - 8;
        // The row is centred on its own middle, so it grows from there; everything in it is placed from its left edge.
        const left = -width / 2;

        const plate = scene.add.graphics()
            .fillStyle(HEX.bgDeep, i === 0 ? 0.92 : 0.8).fillRoundedRect(left, -h / 2, width, h, 14)
            .lineStyle(2, i === 0 ? HEX.gold : HEX.border, 0.9).strokeRoundedRect(left, -h / 2, width, h, 14);
        const rank = scene.add.text(left + 30, 0, `${i + 1}`, textStyle('title', {fontSize: '26px', color: i === 0 ? COLORS.gold : COLORS.text, strokeThickness: 4})).setOrigin(0.5);
        const avatar = createAvatar(scene, left + 80, 0, rowH - 14, player);
        const name = addNameplate(scene, left + 120, 0, player, {maxWidth: width - 260, fontSize: 20});
        name.setX(left + 120 + name.width / 2);
        const points = scene.add.text(left + width - 24, 0, `${standing.points}`, textStyle('meta', {fontSize: '26px', color: COLORS.gold})).setOrigin(1, 0.5);
        const row = scene.add.container(x + width / 2, y + i * rowH + h / 2, [plate, rank, avatar, name, points]);

        popIn(scene, row, {delay: delays[i], duration: ROW_IN_MS, from: 0.85});
        countUp(scene, points, 0, standing.points, {delay: delays[i], duration: COUNT_MS});
        return row;
    });
}

/**
 * A game's final scores on the TV: `title`, everyone's points this game (the state's `standings`), a Continue button
 * when the night waits for one (`continues`), and a town-cast gag from the game's `folder`. Who is an AI is not said
 * here: the night keeps that secret.
 */
export function drawFinalScores(scene, {title, folder, continues = true}) {
    const {standings = []} = scene.session.state.data ?? {};
    scene.setTitle(title);
    drawStandings(scene, standings, {x: HOST_CENTER_X - 320, y: 110, width: 640, max: 8});
    if (continues) addContinueButton(scene, HOST_CENTER_X, scene.reserveFooter(), 'Continue', {width: 300});
    scene.sayGag('game_end', folder, 1200);
}

/** "Humans 1200 vs AI 900" as two big plates side by side, centred on `cx`. */
export function drawTeamTotals(scene, teams, {cx, y, width = 520}) {
    const half = width / 2 - 10;
    const items = [];
    [['HUMANS', teams.humans, HEX.cyan, COLORS.cyan, cx - half / 2 - 10], ['AI', teams.ai, HEX.green, COLORS.green, cx + half / 2 + 10]]
        .forEach(([label, points, hex, css, x]) => {
            items.push(
                scene.add.graphics().fillStyle(HEX.bgDeep, 0.9).fillRoundedRect(x - half / 2, y, half, 120, 18)
                    .lineStyle(3, hex, 1).strokeRoundedRect(x - half / 2, y, half, 120, 18),
                scene.add.text(x, y + 32, label, textStyle('meta', {fontSize: '24px', color: css})).setOrigin(0.5),
                scene.add.text(x, y + 80, `${points}`, textStyle('title', {fontSize: '46px'})).setOrigin(0.5),
            );
            // Both totals count up together, over the same time, so neither side gets there first by design.
            countUp(scene, items.at(-1), 0, points, {delay: 300, duration: 900});
        });
    return items;
}
