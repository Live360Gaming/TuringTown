import {NightScreen} from '../../../game-night/scenes/player/NightScreen.js';
import {withUnit} from '../../format.js';

// The Close Call phone screens that only point at the TV and say how you did.

// After a question: the answer, your guess and what it earned.
export class CloseCallPlayerSpread extends NightScreen {
    constructor() {
        super('CloseCallPlayerSpread');
    }

    lines({answer, unit = '', guesses = []}) {
        const mine = guesses.find(g => g.playerId === this.session.you?.id);
        const body = `It was ${withUnit(answer, unit)}`;
        if (!mine || mine.value == null) return {title: 'Too slow!', body, detail: 'Look at the TV for everyone\'s guesses.'};
        if (mine.off === 0) return {title: 'Exactly right!', body, detail: `+${mine.points} points`};
        return {
            title: mine.points > 0 ? 'Close call!' : 'Not this time',
            body: `${body}\nYou said ${withUnit(mine.value, unit)}`,
            detail: mine.points > 0 ? `+${mine.points} points` : 'No points',
        };
    }
}

// The end of Close Call: your points and place. The night moves on by itself.
export class CloseCallPlayerPodium extends NightScreen {
    constructor() {
        super('CloseCallPlayerPodium');
    }

    lines({standings = []}) {
        const me = this.myPoints(standings);
        return {
            title: 'Close Call is over',
            body: me ? `You scored ${me.points} points` : '',
            detail: me ? `#${me.rank} of ${me.of}` : '',
        };
    }
}
