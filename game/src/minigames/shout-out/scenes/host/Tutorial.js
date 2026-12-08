import {HostTutorial} from '../../../../core/stage/HostTutorial.js';
import {TUTORIAL_STEPS} from '../../data/tutorial.js';

// How to play Shout Out, on the TV (see core/stage/HostTutorial.js).
export class ShoutOutHostTutorial extends HostTutorial {
    constructor() {
        super('ShoutOutHostTutorial', TUTORIAL_STEPS, 'Shout Out');
    }
}
