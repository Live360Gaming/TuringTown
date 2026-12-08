import {HostTutorial} from '../../../../core/stage/HostTutorial.js';
import {loadStageMusic} from '../../../../core/music.js';
import {TUTORIAL_STEPS} from '../../data/tutorial.js';

// How to play, on the TV (see core/stage/HostTutorial.js).
export class TuringTownHostTutorial extends HostTutorial {
    constructor() {
        super('TuringTownHostTutorial', TUTORIAL_STEPS, 'How to play');
    }

    prepare() {
        // The lobby already loaded the announcer lines. A TV refreshed mid-tutorial skipped the lobby, so fetch what is
        // missing: a line that arrives late is skipped for the step already showing, and the rest are voiced.
        loadStageMusic(this);
    }
}
