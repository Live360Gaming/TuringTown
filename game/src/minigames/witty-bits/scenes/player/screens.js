import {PlayerTutorial} from '../../../../core/stage/PlayerTutorial.js';
import {NightScreen} from '../../../game-night/scenes/player/NightScreen.js';
import {TUTORIAL_STEPS} from '../../data/tutorial.js';

// The Witty Bits phone screens that only point at the TV and say how you did.

// The how-to-play plays on the TV; the phone shows the current step, and the leader can skip it.
export class WittyBitsPlayerTutorial extends PlayerTutorial {
    constructor() {
        super('WittyBitsPlayerTutorial', TUTORIAL_STEPS);
    }
}

// After a vote: how your own answer did, or a pointer to the TV.
export class WittyBitsPlayerMatchupResult extends NightScreen {
    constructor() {
        super('WittyBitsPlayerMatchupResult');
    }

    lines({answers = []}) {
        const mine = answers.find(a => a.authorId === this.session.you?.id);
        if (!mine) return {title: 'Results', body: 'Look at the TV to see who wrote what.'};
        if (mine.missing) return {title: 'No answer', body: 'You did not answer this one.', detail: 'Next time!'};
        return {
            title: mine.sweep ? 'Clean sweep!' : mine.votes > 0 ? 'Nice one!' : 'Tough crowd',
            body: `Your answer got ${mine.votes} vote${mine.votes === 1 ? '' : 's'}.`,
            detail: `+${mine.points} points`,
        };
    }
}

// The end of Witty Bits: your points and place. The leader moves the night on.
export class WittyBitsPlayerResults extends NightScreen {
    constructor() {
        super('WittyBitsPlayerResults');
        this.continueLabel = 'Continue';
    }

    lines({standings = []}) {
        const me = this.myPoints(standings);
        return {
            title: 'Witty Bits is over',
            body: me ? `You scored ${me.points} points` : '',
            detail: me ? `#${me.rank} of ${me.of}` : '',
        };
    }
}
