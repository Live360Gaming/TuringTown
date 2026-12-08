import {HOST_CENTER_X} from '../../../../constants.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {HEX, textStyle} from '../../../../core/theme.js';
import {animate, countUp} from '../../../../core/ui/motion.js';
import {REVEAL_MS, staggerDelays} from '../../../../core/ui/motionMath.js';

const BAR_W = 520;
const NAME_W = 260;

/**
 * The suspicion meter on the TV: one bar per player, most suspected first. `meter` comes from the server as
 * [{playerId, alias, votes, percent}] and is built only from votes. The bars grow from zero, and their percentages
 * count up with them, for a little drama.
 * The whole meter sits on one dark plate so it reads over the diner art.
 */
export function addMeter(scene, meter, {y, rowHeight = 44} = {}) {
    const left = HOST_CENTER_X - BAR_W / 2;
    const fontSize = Math.round(Math.max(20, Math.min(28, rowHeight * 0.5)));
    const plateLeft = left - NAME_W - 40;
    const plateW = BAR_W + NAME_W + 40 + 120;
    drawPlate(scene.add.graphics(), plateLeft, y - rowHeight / 2 - 12, plateW, meter.length * rowHeight + 24);
    const delays = staggerDelays(meter.length, {step: 120, duration: 900, budget: REVEAL_MS});
    meter.forEach((level, i) => {
        const rowY = y + i * rowHeight;
        const name = scene.add.text(left - 16, rowY, level.alias, textStyle('name', {fontSize: `${fontSize}px`})).setOrigin(1, 0.5);
        // A very long name shrinks to its column instead of running off the plate.
        if (name.width > NAME_W) name.setScale(NAME_W / name.width);
        scene.add.rectangle(left, rowY, BAR_W, 24, HEX.surfaceRaised).setOrigin(0, 0.5);
        const fill = scene.add.rectangle(left, rowY, BAR_W * level.percent / 100, 24, i === 0 && level.votes > 0 ? HEX.pink : HEX.cyan)
            .setOrigin(0, 0.5).setScale(0, 1);
        animate(scene, {targets: fill, scaleX: 1, duration: 900, delay: delays[i], ease: 'Cubic.easeOut'}, {final: () => fill.setScale(1, 1)});
        const percent = scene.add.text(left + BAR_W + 16, rowY, `${level.percent}%`, textStyle('name', {fontSize: `${fontSize}px`})).setOrigin(0, 0.5);
        // The number climbs with its bar, over the same time.
        countUp(scene, percent, 0, level.percent, {delay: delays[i], duration: 900, format: v => `${v}%`});
    });
}
