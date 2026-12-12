import {HostStage} from '../../../../core/stage/HostStage.js';
import {drawFinalScores} from '../../../game-night/standings.js';

// The end of Witty Bits: everyone's points this game, then Continue.
export class WittyBitsHostResults extends HostStage {
    constructor() {
        super('WittyBitsHostResults');
    }

    build() {
        drawFinalScores(this, {title: 'Witty Bits: final scores', folder: 'witty-bits'});
    }
}
