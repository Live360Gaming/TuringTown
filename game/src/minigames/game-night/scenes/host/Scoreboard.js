import {HOST_WIDTH} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {COLORS, textStyle} from '../../../../core/theme.js';
import {addContinueButton} from '../../../../core/ui/continue.js';
import {drawStandings, drawTeamTotals} from '../../../../core/ui/standings.js';

// Between two games: everyone's points so far, the team totals once no bot is hiding any more, and what is next.
export class GameNightHostScoreboard extends HostStage {
    constructor() {
        super('GameNightHostScoreboard');
    }

    build() {
        const {next, standings = [], teams} = this.session.state.data ?? {};
        this.setTitle('Scoreboard');
        this.setInstruction(next ? `Up next: ${next.title}` : 'Up next: the finale');
        // One of the town cast comments on the standings, above the button.
        const buttonY = this.reserveFooter();
        this.sayGag('scoreboard', undefined, 700);

        const top = this.headerBottom + 20;
        drawStandings(this, standings, {x: 60, y: top, width: 560, max: 8});

        // The right column: one plate holding the team totals (or why they are hidden), level with the standings.
        const rightX = HOST_WIDTH - 340;
        const panelW = 560, panelH = 250;
        drawPlate(this.add.graphics(), rightX - panelW / 2, top, panelW, panelH);
        if (teams) {
            this.add.text(rightX, top + 40, 'Humans vs AI', textStyle('instruction')).setOrigin(0.5);
            drawTeamTotals(this, teams, {cx: rightX, y: top + 84, width: 520});
        } else {
            // A team total could point at the one player whose points it matches, so it stays hidden while a bot (or a
            // possible Saboteur) hides.
            this.add.text(rightX, top + 100, 'The team totals stay secret\nwhile anyone is still hiding.', textStyle('bodyOnArt', {fontSize: '28px', align: 'center'})).setOrigin(0.5);
            this.add.text(rightX, top + 190, 'Who is human? Keep guessing.', textStyle('name', {fontSize: '24px', color: COLORS.gold})).setOrigin(0.5);
        }

        addContinueButton(this, rightX, buttonY, next ? `Play ${next.title}` : 'Continue', {width: 400});
    }
}
