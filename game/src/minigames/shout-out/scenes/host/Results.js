import {HostStage} from '../../../../core/stage/HostStage.js';
import {drawFinalScores} from '../../../../core/ui/standings.js';

// The end of Shout Out: everyone's points this game, then Continue.
export class ShoutOutHostResults extends HostStage {
    constructor() {
        super('ShoutOutHostResults');
    }

    build() {
        drawFinalScores(this, {title: 'Shout Out: final scores', folder: 'shout-out'});
    }
}
