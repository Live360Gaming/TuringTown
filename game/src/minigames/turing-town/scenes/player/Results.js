import {NightScreen} from '../../../../core/stage/NightScreen.js';

// The end of the game, on the phone: who won and your points. The leader (the first player) moves the night on.
export class TuringTownPlayerResults extends NightScreen {
    constructor() {
        super('TuringTownPlayerResults');
        this.continueLabel = 'Continue';
    }

    build() {
        super.build();
        this.timerText.setVisible(false);
    }

    lines({winner, standings = []}) {
        const me = this.myPoints(standings);
        return {
            title: winner === 'Humans' ? 'The humans win!' : 'The AI wins!',
            body: 'Look at the TV to see who wrote what.',
            detail: me ? `You scored ${me.points} points` : '',
        };
    }
}
