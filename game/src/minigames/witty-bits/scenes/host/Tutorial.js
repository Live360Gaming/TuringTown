import {HostTutorial} from '../../../../core/stage/HostTutorial.js';
import {TUTORIAL_STEPS} from '../../data/tutorial.js';

// How to play Witty Bits, on the TV (see core/stage/HostTutorial.js).
export class WittyBitsHostTutorial extends HostTutorial {
    constructor() {
        super('WittyBitsHostTutorial', TUTORIAL_STEPS, 'Witty Bits');
    }
}
