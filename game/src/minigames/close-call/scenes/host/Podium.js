import {HOST_CENTER_X} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {drawStandings} from '../../../game-night/standings.js';

// The end of Close Call: everyone's points this game. The night moves on by itself: Close Call has no Results screen
// to continue from. Who is an AI is not said here: the night keeps that secret.
export class CloseCallHostPodium extends HostStage {
    constructor() {
        super('CloseCallHostPodium');
    }

    build() {
        const {standings = []} = this.session.state.data ?? {};
        this.setTitle('Close Call: final scores');
        drawStandings(this, standings, {x: HOST_CENTER_X - 320, y: 110, width: 640, max: 8});
        this.sayGag('game_end', 'close-call', 1200);
    }
}
