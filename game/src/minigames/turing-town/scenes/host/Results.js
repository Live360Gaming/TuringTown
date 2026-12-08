import {HOST_CENTER_X, HOST_HEIGHT, HOST_WIDTH} from '../../../../constants.js';
import {createAvatar} from '../../../../core/characters.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {createTextButton} from '../../../../core/ui/Button.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {getNarration} from '../../../../core/narration/index.js';
import {truthKey} from '../../narration.js';
import {COLORS, readableOn, textStyle} from '../../../../core/theme.js';
import {narrationEntry} from '../../../../narration/registry.js';
import {fadeIn, popIn} from '../../../../core/ui/motion.js';
import {REVEAL_MS, staggerDelays} from '../../../../core/ui/motionMath.js';

// The end of the game: who won, and who was a bot all along.
export class TuringTownHostResults extends HostStage {
    constructor() {
        super('TuringTownHostResults');
    }

    build() {
        const {winner, roles = [], hotSeatWasTheirs} = this.session.state.data ?? {};
        const humansWon = winner === 'Humans';
        this.setTitle(humansWon ? 'The humans win!' : 'The bots win!');

        this.setInstruction(humansWon ? 'A bot was caught.' : 'The bots blended in perfectly.');

        const byId = new Map(this.session.roster.map(player => [player.id, player]));
        const shown = roles.filter(role => byId.has(role.playerId));
        const gap = Math.min(170, (HOST_WIDTH - 140) / Math.max(shown.length, 1));
        const startX = HOST_CENTER_X - ((shown.length - 1) * gap) / 2;

        // Everyone on one plate, so the names and roles read over the diner.
        const rowW = Math.max(shown.length * gap, 360) + 20;
        drawPlate(this.add.graphics(), HOST_CENTER_X - rowW / 2, 222, rowW, 222);

        // Seat by seat, left to right, each one the same way whatever it was: who, then what they were.
        const delays = staggerDelays(shown.length, {start: 200, step: 160, duration: 300, budget: REVEAL_MS - 200});
        shown.forEach((role, i) => {
            const player = byId.get(role.playerId);
            const x = startX + i * gap;
            popIn(this, createAvatar(this, x, 296, 100, player), {delay: delays[i], duration: 300});
            const name = this.add.text(x, 378, role.alias, textStyle('name', {
                fontSize: '20px', color: readableOn(player.color, COLORS.bgDeep),
            })).setOrigin(0.5);
            if (name.width > gap - 12) name.setScale((gap - 12) / name.width);
            const chip = this.add.text(x, 414, role.wasBot ? 'BOT' : role.imposter ? 'IMPOSTER' : 'HUMAN', textStyle('name', {
                fontSize: '26px', color: role.wasBot ? COLORS.green : role.imposter ? COLORS.gold : COLORS.text,
            })).setOrigin(0.5);
            fadeIn(this, name, {delay: delays[i]});
            fadeIn(this, chip, {delay: delays[i] + 200});
        });

        // Queued behind the ending line, if that is still being said.
        const truth = truthKey(hotSeatWasTheirs);
        if (truth) {
            fadeIn(this, this.platedText(HOST_CENTER_X, 500, narrationEntry(truth).transcript, textStyle('instruction', {
                fontSize: '30px', color: COLORS.gold, align: 'center', wordWrap: {width: 1080, useAdvancedWrap: true},
            })), {delay: (delays.at(-1) ?? 0) + 400});
            getNarration(this.game).enqueue([truth], {occurrence: 'truth'});
        }

        this.statusText = this.platedText(HOST_CENTER_X, 572, '', textStyle('name', {fontSize: '24px', color: COLORS.danger}));
        this.stageSeq = this.session.state.stageSeq;
        this.continueBtn = createTextButton(this, HOST_CENTER_X, HOST_HEIGHT - 70, 'Continue', () => this.continueNight(), {width: 320, height: 64, fontSize: '30px'});
    }

    // On to the next game of the night (or the finale). The press names this screen, so it counts once.
    continueNight() {
        const visit = this.visit;
        this.continueBtn.setEnabled(false);
        this.statusText.setText('');
        this.session.invoke('ContinueNight', this.stageSeq).catch(err => {
            if (!this.isCurrent(visit)) return;
            this.continueBtn.setEnabled(true);
            this.statusText.setText(hubErrorMessage(err));
        });
    }
}
