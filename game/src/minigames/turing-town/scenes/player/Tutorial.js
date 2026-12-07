import {PlayerTutorial} from '../../../../core/stage/PlayerTutorial.js';
import {TUTORIAL_STEPS} from '../../data/tutorial.js';

// The how-to-play plays on the TV. The phone points there and shows the current step's title and caption.
// The leader (the first player to join) can skip it for everyone.
export class TuringTownPlayerTutorial extends PlayerTutorial {
    constructor() {
        super('TuringTownPlayerTutorial', TUTORIAL_STEPS);
    }
}
