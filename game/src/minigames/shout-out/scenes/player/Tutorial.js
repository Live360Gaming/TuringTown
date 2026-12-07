import {PlayerTutorial} from '../../../../core/stage/PlayerTutorial.js';
import {TUTORIAL_STEPS} from '../../data/tutorial.js';

// The how-to-play plays on the TV; the phone shows the current step, and the leader can skip it.
export class ShoutOutPlayerTutorial extends PlayerTutorial {
    constructor() {
        super('ShoutOutPlayerTutorial', TUTORIAL_STEPS);
    }
}
