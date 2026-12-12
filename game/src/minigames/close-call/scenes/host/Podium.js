import {HostStage} from '../../../../core/stage/HostStage.js';
import {drawFinalScores} from '../../../../core/ui/standings.js';

// The end of Close Call: everyone's points this game. The night moves on by itself: Close Call has no Results screen
// to continue from.
export class CloseCallHostPodium extends HostStage {
    constructor() {
        super('CloseCallHostPodium');
    }

    build() {
        drawFinalScores(this, {title: 'Close Call: final scores', folder: 'close-call', continues: false});
    }
}
