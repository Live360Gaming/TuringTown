// The caption of a line said on the TV: who is talking (a town-cast gag names its speaker), the words, and the AI
// host's line under them in gold, on one plate. The lobby and every game screen draw it the same way.
import {HOST_CENTER_X, HOST_WIDTH} from '../../constants.js';
import {narrationEntry, SPEAKERS} from '../../narration/registry.js';
import {COLORS, textStyle} from '../theme.js';
import {fadeIn} from './motion.js';
import {drawPlate} from './Plate.js';

const FULL_WIDTH = HOST_WIDTH - 140;
const LOOK = {alpha: 0.94, edgeAlpha: 0.7, radius: 18};

/**
 * Draws the caption of narration line `key`, or of a line that is not recorded, given as {transcript, speaker}. The plate ends at `bottom`, or is centred on `centerY`; it spans the TV,
 * or with `fit` hugs its words. Returns {top, destroy(), active}.
 */
export function showCaption(scene, line, {hostLine = null, bottom = null, centerY = null, fit = false, fade = false} = {}) {
    const entry = typeof line === 'string' ? narrationEntry(line) : line;
    const wrap = {width: fit ? 820 : HOST_WIDTH - 200, useAdvancedWrap: true};
    const speaker = entry.speaker ? scene.add.text(0, 0, (SPEAKERS[entry.speaker] ?? '').toUpperCase(),
        textStyle('meta', {fontSize: '16px', color: COLORS.gold})).setOrigin(0.5, 0) : null;
    // The words first, so the plate can be as tall as they need.
    const words = scene.add.text(0, 0, entry.transcript, textStyle('instruction', {fontSize: '24px', align: 'center', wordWrap: wrap}))
        .setOrigin(0.5, 0);
    const host = hostLine ? scene.add.text(0, 0, hostLine, textStyle('instruction', {
        fontSize: '22px', color: COLORS.gold, align: 'center', wordWrap: wrap,
    })).setFontStyle('italic').setOrigin(0.5, 0) : null;

    speaker?.setY(12);
    words.setY(speaker ? speaker.y + speaker.height + 4 : 14);
    host?.setY(words.y + words.height + 8);
    const height = (host ?? words).y + (host ?? words).height + 14;
    const width = fit ? Math.max(speaker?.width ?? 0, words.width, host?.width ?? 0) + 48 : FULL_WIDTH;
    const top = centerY != null ? centerY - height / 2 : bottom - height;

    const plate = drawPlate(scene.add.graphics(), -width / 2, 0, width, height, LOOK);
    const box = scene.add.container(HOST_CENTER_X, top, [plate, speaker, words, host].filter(Boolean)).setDepth(20);
    if (fade) fadeIn(scene, box);
    return {
        top,
        get active() {
            return box.active;
        },
        destroy: () => box.active && box.destroy(),
    };
}
